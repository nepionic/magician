using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Nepionic_Magician.Handlers;
using Nepionic_Magician.Http;
using Nepionic_Magician.Options;
using Nepionic_Magician.Services;

namespace Nepionic_Magician
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [Guid(PackageGuids.PackageGuidString)]
    // Two independent autoload triggers, not one: SolutionExists alone would never fire for a
    // solution-less devenv session, but POST /solution (create a project from nothing) specifically
    // needs the REST server running with NO solution open yet. NoSolution covers that; SolutionExists
    // keeps the previous behavior for the common case of launching straight into an existing project.
    // The already-built process-wide singleton guard in InitializeAsync makes it safe if both ever
    // fire in the same session.
    [ProvideAutoLoad(VSConstants.UICONTEXT.NoSolution_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideBindingPath]
    public sealed class NepionicMagicianPackage : AsyncPackage
    {
        // Process-lifetime singleton rather than an instance field: TwinCAT XAE solutions fire the
        // SolutionExists autoload UI context twice even on a normal (non-restart) launch - observed
        // via ActivityLog showing a second "Begin package load [NepionicMagicianPackage]" that fails
        // with "SetSite failed" every time, not just during a forced Config->Run restart. A second
        // HttpListener.Start() on the same port while the first instance's listener is still bound
        // would throw; making the server a guarded, process-wide singleton makes the (apparently
        // routine) second attempt a safe no-op instead of a visible failure.
        private static readonly object InitLock = new object();
        private static HttpServer s_httpServer;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await base.InitializeAsync(cancellationToken, progress);
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            lock (InitLock)
            {
                if (s_httpServer != null)
                {
                    ActivityLog.LogInformation(
                        nameof(NepionicMagicianPackage),
                        "Nepionic_Magician: REST API already running for this process; skipping duplicate start.");
                    return;
                }
            }

            IVsOutputWindowPane outputPane = await CreateOutputPaneAsync();

            var sysManagerService = new TcSysManagerService();
            var adsService = new TcAdsService();
            var plcService = new TcPlcService(sysManagerService);
            var plcCodeService = new TcPlcCodeService(sysManagerService);
            var projectService = new TcProjectService(sysManagerService);
            var runtimeService = new RuntimeService();
            var debuggerService = new TcDebuggerService(sysManagerService);
            var buildService = new TcBuildService(sysManagerService);

            var router = new Router();
            SolutionHandlers.Register(router, sysManagerService, adsService, projectService, buildService);
            AdsHandlers.Register(router, adsService, sysManagerService);
            PlcHandlers.Register(router, plcService, plcCodeService);
            RuntimeHandlers.Register(router, runtimeService);
            DebuggerHandlers.Register(router, debuggerService);
            IdeHandlers.Register(router, sysManagerService);
            ApiDocs.Register(router);

            var httpServer = new HttpServer(router);
            if (outputPane != null)
            {
                httpServer.RequestLogger = line => outputPane.OutputStringThreadSafe(line + Environment.NewLine);
            }

            // Tries PreferredPort first, then increments if taken - so multiple concurrent VS
            // instances each running this extension get their own port automatically.
            httpServer.Start(ServerOptions.PreferredPort, ServerOptions.MaxPortAttempts);

            lock (InitLock)
            {
                s_httpServer = httpServer;
            }

            string message = $"Nepionic_Magician: REST API listening on http://127.0.0.1:{httpServer.Port}/";
            ActivityLog.LogInformation(nameof(NepionicMagicianPackage), message);
            outputPane?.OutputStringThreadSafe(message + Environment.NewLine);

            // A one-shot status bar flash on startup - NOT a persistent indicator. There is no
            // supported public API for a truly persistent status bar icon or text (only
            // IVsStatusbar's text/progress/animation regions, Animation only accepts VS's own
            // built-in stock icons, and FreezeOutput does not actually stop VS's own subsequent
            // SetText calls like "Ready" from overwriting it - confirmed by testing, not just docs).
            // The Output window pane above is the actual persistent, reliable indicator.
            if (await GetServiceAsync(typeof(SVsStatusbar)) is IVsStatusbar statusBar)
            {
                statusBar.SetText(message);
            }
        }

        private async Task<IVsOutputWindowPane> CreateOutputPaneAsync()
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!(await GetServiceAsync(typeof(SVsOutputWindow)) is IVsOutputWindow outputWindow))
            {
                return null;
            }

            Guid paneGuid = PackageGuids.OutputPaneGuid;
            outputWindow.CreatePane(ref paneGuid, "Nepionic_Magician", 1, 1);
            outputWindow.GetPane(ref paneGuid, out IVsOutputWindowPane pane);
            return pane;
        }

        protected override void Dispose(bool disposing)
        {
            // Deliberately does NOT stop s_httpServer here - see the field comment above. The
            // listener is process-lifetime; the OS reclaims the socket on process exit.
            base.Dispose(disposing);
        }
    }
}
