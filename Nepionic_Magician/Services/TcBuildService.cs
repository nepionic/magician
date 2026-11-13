using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// Build/rebuild/clean through VS's solution build manager - the same machinery the UI's build
    /// commands drive (traced live: PLC project context menu = VSStd97 892/893/895, Selection =
    /// 886/887/889, Solution = 882/883/885) - but always targeting a project explicitly by its
    /// IVsHierarchy instead of depending on Solution Explorer selection/focus, which is what the
    /// Selection commands act on (Ctrl+B with an editor focused builds that document's project).
    ///
    /// StartSimpleUpdate* only starts the build; completion and per-project results arrive via
    /// IVsUpdateSolutionEvents2 on the UI thread, which the request awaits with a timeout.
    ///
    /// Unsaved edits: VERIFIED live that a PLC build compiles TwinCAT's in-memory project model (an
    /// unsaved declaration ended up in the regenerated .tmc) AND that TwinCAT writes the edited POU
    /// to disk during the build - even though VS's save-before-build query is suppressed and answered
    /// "no" below. So the build saves and compiles whatever is loaded in the IDE; the suppression
    /// only stops VS's own save prompt from appearing. Future work: refuse (UNSAVED_CHANGES) or
    /// report which documents were unsaved before the build.
    /// </summary>
    internal sealed class TcBuildService
    {
        // Suppress VS's "projects are out of date - build?" and "save changes before build?" prompts...
        private const uint SuppressPrompts =
            (uint)(VSSOLNBUILDUPDATEFLAGS.SBF_SUPPRESS_OUTOFDATE_QUERY | VSSOLNBUILDUPDATEFLAGS.SBF_SUPPRESS_SAVEBEFOREBUILD_QUERY);

        // ...and answer them: out-of-date -> build (VSSBQR_OUTOFDATE_QUERY_YES = 0), save -> no. "No"
        // only applies to VS's prompt - TwinCAT still saves edited PLC objects itself (see class doc).
        private const uint DefaultQueryResults = (uint)VSSOLNBUILDQUERYRESULTS.VSSBQR_SAVEBEFOREBUILD_QUERY_NO;

        private const int DefaultTimeoutSeconds = 600;

        private readonly TcSysManagerService _sysManagerService;
        private readonly SemaphoreSlim _buildLock = new SemaphoreSlim(1, 1);

        public TcBuildService(TcSysManagerService sysManagerService)
        {
            _sysManagerService = sysManagerService;
        }

        public async Task<BuildResponse> BuildSolutionAsync(BuildRequest request)
        {
            string target = ParseTarget(request);
            uint flags = OperationFlags(target) | SuppressPrompts;

            return await RunBuildAsync(target, null, request, buildManager =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return buildManager.StartSimpleUpdateSolutionConfiguration(flags, DefaultQueryResults, 1);
            });
        }

        /// <summary>
        /// id = project GUID (with or without braces), unique name (e.g. "Dingo.tsproj"), or a project
        /// name that matches exactly one project. Names are not unique across a solution (the solution
        /// and a project can share one; so can PLC projects in different TwinCAT projects), so an
        /// ambiguous name is rejected with the candidates rather than guessed.
        /// </summary>
        public async Task<BuildResponse> BuildProjectAsync(string id, BuildRequest request)
        {
            string target = ParseTarget(request);
            KeyValuePair<IVsHierarchy, HierarchyProjectInfo> project = await ResolveProjectAsync(id);
            HierarchyProjectInfo info = project.Value;

            // Mirrors the UI: Clean is greyed out for TwinCAT projects (.tsproj) and standalone PLC
            // projects (.tspproj) in both the context menu and the menu bar (confirmed by the user).
            if (target == "clean" && (info.Kind == "tsproj" || info.Kind == "tspproj"))
            {
                throw new ApiException(
                    $"Clean is not available for a .{info.Kind} (greyed out in TwinCAT's UI); clean its PLC projects individually or use POST /solution/build {{target:\"clean\"}}.",
                    "CLEAN_NOT_SUPPORTED");
            }

            // Building, rebuilding or cleaning a logged-in PLC project fails with no reason given
            // anywhere (observed live for clean and for build: the build manager reports the project
            // failed in ~0.05s, Build pane/TwinCAT pane/Error List say nothing) - CODESYS's own Clean is
            // disabled while the application is logged in. Refuse up front with the actual reason.
            if (info.Kind == "plcproj" && await IsPlcLoggedInAsync(project.Key))
            {
                throw new ApiException(
                    $"PLC project '{info.Name}' is logged in; log out before {target}ing it (logging out does not stop the PLC).",
                    "PLC_LOGGED_IN");
            }

            if (!info.Buildable)
            {
                throw new ApiException($"Project '{info.UniqueName}' has no buildable active configuration.", "PROJECT_NOT_BUILDABLE");
            }

            uint flags = OperationFlags(target) | SuppressPrompts;
            IVsHierarchy hierarchy = project.Key;

            return await RunBuildAsync(target, info, request, buildManager =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return buildManager.StartSimpleUpdateProjectConfiguration(hierarchy, null, null, flags, DefaultQueryResults, 1);
            });
        }

        /// <summary>
        /// A .plcproj's automation object (VSHPROPID_ExtObject -> EnvDTE.Project.Object) implements
        /// ITcPlcOnline (seen in GET /solution/projects objectTypeName). If it can't be read, report
        /// not logged in and let the build manager's own result stand.
        /// </summary>
        private static async Task<bool> IsPlcLoggedInAsync(IVsHierarchy hierarchy)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                if (hierarchy.GetProperty((uint)VSConstants.VSITEMID.Root, (int)__VSHPROPID.VSHPROPID_ExtObject, out object ext) == VSConstants.S_OK
                    && ext is EnvDTE.Project dteProject
                    && dteProject.Object is TCatSysManagerLib.ITcPlcOnline online)
                {
                    return online.IsLoggedIn;
                }
            }
            catch
            {
                // fall through
            }

            return false;
        }

        private static string ParseTarget(BuildRequest request)
        {
            string target = string.IsNullOrWhiteSpace(request?.Target) ? "build" : request.Target.Trim().ToLowerInvariant();
            if (target != "build" && target != "rebuild" && target != "clean")
            {
                throw new ApiException($"Invalid target '{request?.Target}'. Must be one of: build, rebuild, clean.", "INVALID_BUILD_TARGET");
            }

            return target;
        }

        /// <summary>
        /// Rebuild = BUILD | FORCE_UPDATE. UNVERIFIED that this is exactly what VS's own Rebuild
        /// commands use - compare the Build pane ("Rebuild All started/…") against the UI's output.
        /// </summary>
        private static uint OperationFlags(string target)
        {
            switch (target)
            {
                case "clean":
                    return (uint)VSSOLNBUILDUPDATEFLAGS.SBF_OPERATION_CLEAN;
                case "rebuild":
                    return (uint)(VSSOLNBUILDUPDATEFLAGS.SBF_OPERATION_BUILD | VSSOLNBUILDUPDATEFLAGS.SBF_OPERATION_FORCE_UPDATE);
                default:
                    return (uint)VSSOLNBUILDUPDATEFLAGS.SBF_OPERATION_BUILD;
            }
        }

        private async Task<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>> ResolveProjectAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ApiException("Project id is required (GUID, unique name, or unambiguous name).", "PROJECT_ID_REQUIRED");
            }

            List<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>> projects = await _sysManagerService.EnumerateProjectHierarchiesAsync();

            if (Guid.TryParse(id, out Guid wanted))
            {
                foreach (KeyValuePair<IVsHierarchy, HierarchyProjectInfo> project in projects)
                {
                    if (Guid.TryParse(project.Value.ProjectGuid, out Guid guid) && guid == wanted)
                    {
                        return project;
                    }
                }

                throw new ApiException($"No project with GUID {wanted:B}.", "PROJECT_NOT_FOUND", Candidates(projects));
            }

            foreach (KeyValuePair<IVsHierarchy, HierarchyProjectInfo> project in projects)
            {
                if (string.Equals(project.Value.UniqueName, id, StringComparison.OrdinalIgnoreCase))
                {
                    return project;
                }
            }

            var byName = new List<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>>();
            foreach (KeyValuePair<IVsHierarchy, HierarchyProjectInfo> project in projects)
            {
                if (string.Equals(project.Value.Name, id, StringComparison.OrdinalIgnoreCase))
                {
                    byName.Add(project);
                }
            }

            if (byName.Count == 1)
            {
                return byName[0];
            }

            if (byName.Count > 1)
            {
                throw new ApiException(
                    $"'{id}' matches {byName.Count} projects - use the project GUID instead.",
                    "PROJECT_AMBIGUOUS",
                    Candidates(byName));
            }

            throw new ApiException($"Project not found: {id}", "PROJECT_NOT_FOUND", Candidates(projects));
        }

        private static List<object> Candidates(List<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>> projects)
        {
            var candidates = new List<object>();
            foreach (KeyValuePair<IVsHierarchy, HierarchyProjectInfo> project in projects)
            {
                candidates.Add(new
                {
                    name = project.Value.Name,
                    uniqueName = project.Value.UniqueName,
                    projectGuid = project.Value.ProjectGuid,
                    kind = project.Value.Kind
                });
            }

            return candidates;
        }

        private async Task<BuildResponse> RunBuildAsync(
            string target, HierarchyProjectInfo project, BuildRequest request, Func<IVsSolutionBuildManager2, int> start)
        {
            if (!await _buildLock.WaitAsync(0))
            {
                throw new ApiException("Another build requested through the API is still running.", "BUILD_IN_PROGRESS");
            }

            try
            {
                HashSet<string> preExisting = await _sysManagerService.CaptureErrorSnapshotAsync();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                var buildManager = Package.GetGlobalService(typeof(SVsSolutionBuildManager)) as IVsSolutionBuildManager2;
                var solution = Package.GetGlobalService(typeof(SVsSolution)) as IVsSolution;
                if (buildManager == null || solution == null)
                {
                    throw new ApiException("Could not obtain the solution build manager.", "BUILD_MANAGER_UNAVAILABLE");
                }

                if (buildManager.QueryBuildManagerBusy(out int busy) == VSConstants.S_OK && busy != 0)
                {
                    throw new ApiException("VS is already building.", "BUILD_IN_PROGRESS");
                }

                var sink = new BuildEventSink(solution);
                ErrorHandler.ThrowOnFailure(buildManager.AdviseUpdateSolutionEvents(sink, out uint cookie));
                try
                {
                    int hr = start(buildManager);
                    if (ErrorHandler.Failed(hr))
                    {
                        throw new ApiException($"The build manager refused to start the build (HRESULT 0x{hr:X8}).", "BUILD_START_FAILED");
                    }

                    int timeoutSeconds = request?.TimeoutSeconds > 0 ? request.TimeoutSeconds.Value : DefaultTimeoutSeconds;
                    Task finished = await Task.WhenAny(sink.Completion, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds)));
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (finished != sink.Completion)
                    {
                        throw new ApiException(
                            $"Build did not report completion within {timeoutSeconds}s - it may still be running.",
                            "BUILD_TIMEOUT");
                    }
                }
                finally
                {
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    buildManager.UnadviseUpdateSolutionEvents(cookie);
                }

                BuildResponse response = await _sysManagerService.DescribeBuildResultAsync(target, project?.UniqueName, preExisting);
                response.ProjectGuid = project?.ProjectGuid;
                response.Succeeded = sink.Succeeded && !sink.Cancelled;
                response.Cancelled = sink.Cancelled;
                response.Projects = sink.Projects;

                response.BuildPaneText = await ReadBuildPaneAfterCompletionAsync();

                foreach (string line in (response.BuildPaneText ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                {
                    if (line.StartsWith("==========", StringComparison.Ordinal))
                    {
                        response.SummaryLines.Add(line);
                    }
                }

                return response;
            }
            finally
            {
                _buildLock.Release();
            }
        }

        /// <summary>
        /// VS writes the "========== Build: … ==========" / "========== … completed at …" footer AFTER
        /// UpdateSolution_Done fires (observed live: an immediate read had no footer, a read moments
        /// later did), so poll the pane briefly for the "completed at" line before returning it.
        /// </summary>
        private async Task<string> ReadBuildPaneAfterCompletionAsync()
        {
            string text = null;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    text = await _sysManagerService.GetOutputPaneTextAsync("Build");
                }
                catch (ApiException)
                {
                    text = null;
                }

                if (text != null && text.IndexOf("==========", StringComparison.Ordinal) >= 0
                    && text.IndexOf(" completed at ", StringComparison.Ordinal) >= 0)
                {
                    return text;
                }

                await Task.Delay(250);
            }

            return text; // footer never appeared within ~10s - return what's there
        }

        /// <summary>
        /// Collects the build manager's completion events. VS raises these on the UI thread; nothing
        /// here throws back into VS (a COM callback is the wrong place to surface an error).
        /// </summary>
        private sealed class BuildEventSink : IVsUpdateSolutionEvents2
        {
            private readonly IVsSolution _solution;
            private readonly TaskCompletionSource<bool> _completion = new TaskCompletionSource<bool>();

            public BuildEventSink(IVsSolution solution)
            {
                _solution = solution;
            }

            public Task Completion => _completion.Task;
            public bool Succeeded { get; private set; }
            public bool Cancelled { get; private set; }
            public List<BuildProjectResult> Projects { get; } = new List<BuildProjectResult>();

            public int UpdateSolution_Begin(ref int pfCancelUpdate) => VSConstants.S_OK;

            public int UpdateSolution_StartUpdate(ref int pfCancelUpdate) => VSConstants.S_OK;

            public int UpdateSolution_Done(int fSucceeded, int fModified, int fCancelCommand)
            {
                Succeeded = fSucceeded != 0;
                Cancelled = Cancelled || fCancelCommand != 0;
                _completion.TrySetResult(true);
                return VSConstants.S_OK;
            }

            public int UpdateSolution_Cancel()
            {
                Cancelled = true;
                _completion.TrySetResult(true);
                return VSConstants.S_OK;
            }

            public int OnActiveProjectCfgChange(IVsHierarchy pIVsHierarchy) => VSConstants.S_OK;

            public int UpdateProjectCfg_Begin(IVsHierarchy pHierProj, IVsCfg pCfgProj, IVsCfg pCfgSln, uint dwAction, ref int pfCancel) => VSConstants.S_OK;

            public int UpdateProjectCfg_Done(IVsHierarchy pHierProj, IVsCfg pCfgProj, IVsCfg pCfgSln, uint dwAction, int fSuccess, int fCancel)
            {
                var result = new BuildProjectResult { Succeeded = fSuccess != 0 };
                if (ThreadHelper.CheckAccess())
                {
#pragma warning disable VSTHRD010 // guarded by ThreadHelper.CheckAccess() above
                    try
                    {
                        if (_solution.GetUniqueNameOfProject(pHierProj, out string uniqueName) == VSConstants.S_OK)
                        {
                            result.UniqueName = uniqueName;
                        }

                        if (pHierProj.GetProperty((uint)VSConstants.VSITEMID.Root, (int)__VSHPROPID.VSHPROPID_Name, out object name) == VSConstants.S_OK)
                        {
                            result.Name = name as string;
                        }

                        result.ProjectGuid = TcSysManagerService.GetProjectIdGuid(pHierProj);
                    }
                    catch
                    {
                        // Leave whatever could be read; the success flag is what matters.
                    }
#pragma warning restore VSTHRD010
                }

                Projects.Add(result);
                return VSConstants.S_OK;
            }
        }
    }
}
