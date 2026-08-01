using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// Wraps EnvDTE.Debugger/Breakpoints/Expression - the standard VS debugger automation surface,
    /// not anything TwinCAT-specific. Whether TwinCAT PLC online/debugging (ITcPlcOnline.Login,
    /// already used by TcPlcService) actually routes through this same Debugger object (i.e. whether
    /// TwinCAT registers as a VS debug engine the way a managed/native debug session would) is
    /// UNVERIFIED as of this writing - GetStatusAsync is the empirical probe for that question.
    /// </summary>
    internal sealed class TcDebuggerService
    {
        private readonly TcSysManagerService _sysManagerService;

        public TcDebuggerService(TcSysManagerService sysManagerService)
        {
            _sysManagerService = sysManagerService;
        }

        private async Task<Debugger2> GetDebuggerAsync()
        {
            DTE2 dte = await _sysManagerService.GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            Debugger2 debugger = dte.Debugger as Debugger2;
            if (debugger == null)
            {
                throw new ApiException("Could not obtain the DTE Debugger service.", "DEBUGGER_UNAVAILABLE");
            }

            return debugger;
        }

        /// <summary>
        /// Tries to drive an already-active TC PLC debug session (halted at a breakpoint) via the
        /// generic EnvDTE.Debugger control methods (Go/StepOver/StepInto/StepOut/Break), even though
        /// GetStatusAsync shows CurrentMode staying dbgDesignMode. Session-CONTROL (resume/step) may
        /// behave differently from session-ADDRESSING (Breakpoints.Add by file/line, which we already
        /// know fails since the PLC editor isn't a standard text document) - genuinely unverified
        /// until tested against a live halted session.
        /// </summary>
        public async Task<string> TryDebugActionAsync(string action)
        {
            Debugger2 debugger = await GetDebuggerAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                switch (action?.ToLowerInvariant())
                {
                    case "go": debugger.Go(false); break;
                    case "stepover": debugger.StepOver(false); break;
                    case "stepinto": debugger.StepInto(false); break;
                    case "stepout": debugger.StepOut(false); break;
                    case "break": debugger.Break(false); break;
                    default: throw new ApiException("action must be one of: go, stepover, stepinto, stepout, break.", "INVALID_ACTION");
                }
            }
            catch (ApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return "EXCEPTION: " + ex.Message;
            }

            return "OK - no exception thrown";
        }

        public async Task<DebuggerStatusResponse> GetStatusAsync()
        {
            Debugger2 debugger = await GetDebuggerAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            return new DebuggerStatusResponse
            {
                CurrentMode = SafeGet(() => debugger.CurrentMode.ToString()),
                LastBreakReason = SafeGet(() => debugger.LastBreakReason.ToString()),
                CurrentProcessName = SafeGet(() => debugger.CurrentProcess?.Name),
                CurrentProgramName = SafeGet(() => debugger.CurrentProgram?.Name),
                BreakpointCount = SafeGet(() => debugger.Breakpoints?.Count) ?? 0,
                HasCurrentStackFrame = SafeGet(() => debugger.CurrentStackFrame != null)
            };
        }

        private static T SafeGet<T>(Func<T> getter)
        {
            try
            {
                return getter();
            }
            catch
            {
                return default;
            }
        }

        /// <summary>
        /// Opens a file via the standard DTE.ItemOperations.OpenFile (the same path a Solution
        /// Explorer double-click takes) and reports what came back - specifically whether the
        /// resulting Document/Window is a normal text-editor-backed document (Object("TextDocument")
        /// succeeds) or something else (a custom editor factory, e.g. TwinCAT's own IEC POU editor,
        /// which a plain double-click on a .TcPOU file in Solution Explorer opens instead of the
        /// generic text editor). Diagnostic for the "can EnvDTE.Debugger.Breakpoints.Add(File,Line)
        /// even address this document" question - a custom editor may not expose the interfaces that
        /// require.
        /// </summary>
        public async Task<OpenDocumentDiagnosticResponse> OpenDocumentDiagnosticAsync(string path)
        {
            DTE2 dte = await _sysManagerService.GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                dte.ItemOperations.OpenFile(path);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to open file: " + ex.Message, "OPEN_FILE_FAILED");
            }

            Document doc = dte.ActiveDocument;
            Window win = dte.ActiveWindow;

            var response = new OpenDocumentDiagnosticResponse
            {
                DocumentFullName = SafeGet(() => doc?.FullName),
                DocumentKind = SafeGet(() => doc?.Kind),
                DocumentType = SafeGet(() => doc?.Type),
                DocumentLanguage = SafeGet(() => doc?.Language),
                WindowCaption = SafeGet(() => win?.Caption),
                WindowType = SafeGet(() => win?.Type.ToString()),
                WindowObjectTypeName = SafeGet(() => DescribeComObject(win?.Object)),
                DocumentObjectTypeName = SafeGet(() => DescribeComObject(doc?.Object(""))),
                IsTextDocument = SafeGet(() => doc?.Object("TextDocument") is TextDocument)
            };

            if (response.IsTextDocument == true)
            {
                try
                {
                    var textDoc = (TextDocument)doc.Object("TextDocument");
                    response.TextDocumentLineCount = textDoc.EndPoint.Line;
                }
                catch
                {
                    // best-effort
                }
            }

            return response;
        }

        private static string DescribeComObject(object obj)
        {
            if (obj == null)
            {
                return null;
            }

            Type t = obj.GetType();
            // Late-bound COM objects report as System.__ComObject via reflection - GetIUnknownForObject +
            // known-interface probing isn't worth it here; the raw CLR type name plus a same-object
            // marshaled-interface probe against a few EnvDTE types is enough to be informative.
            var names = new System.Collections.Generic.List<string> { t.FullName };
            if (obj is TextDocument) names.Add("EnvDTE.TextDocument");
            if (obj is CodeModel) names.Add("EnvDTE.CodeModel");
            return string.Join(",", names);
        }

        /// <summary>Full type name + declaring assembly location for a live COM/.NET object - lets a
        /// caller find and reflect over the exact DLL on disk (e.g. the assembly implementing
        /// TwinCAT's custom PLC POU editor) without guessing paths.</summary>
        public async Task<AssemblyInfoResponse> GetOpenDocumentAssemblyInfoAsync()
        {
            DTE2 dte = await _sysManagerService.GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            object obj = SafeGet(() => dte.ActiveWindow?.Object);
            if (obj == null)
            {
                throw new ApiException("No active window / no Object on it.", "NO_ACTIVE_WINDOW");
            }

            Type t = obj.GetType();
            return new AssemblyInfoResponse
            {
                TypeFullName = t.FullName,
                AssemblyFullName = t.Assembly.FullName,
                AssemblyLocation = SafeGet(() => t.Assembly.Location)
            };
        }
    }
}
