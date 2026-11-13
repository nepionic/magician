using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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

        private const int MaxTraceEntries = 2000;
        private readonly object _traceLock = new object();
        private readonly List<CommandTraceEntry> _traceEntries = new List<CommandTraceEntry>();

        // Must be held in a field: EnvDTE event sources are COM objects, and the event subscription
        // silently stops firing once the RCW is garbage collected.
        private CommandEvents _commandEvents;
        private DTE2 _traceDte;

        /// <summary>
        /// Starts (or restarts, clearing previous entries) recording every command VS dispatches -
        /// menu, context menu, toolbar, keyboard - via EnvDTE CommandEvents subscribed with the
        /// empty GUID / ID 0, which means "all commands". Observation only: nothing is cancelled or
        /// altered. Anything a TwinCAT/CODESYS menu handles internally without going through VS
        /// command dispatch will NOT show up here.
        /// </summary>
        public async Task<CommandTraceResponse> StartCommandTraceAsync()
        {
            DTE2 dte = await _sysManagerService.GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            StopCommandTraceCore();
            lock (_traceLock)
            {
                _traceEntries.Clear();
            }

            _traceDte = dte;
            _commandEvents = dte.Events.get_CommandEvents("{00000000-0000-0000-0000-000000000000}", 0);
            _commandEvents.BeforeExecute += OnBeforeExecute;
            _commandEvents.AfterExecute += OnAfterExecute;

            return GetCommandTrace();
        }

        public async Task<CommandTraceResponse> StopCommandTraceAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            StopCommandTraceCore();
            return GetCommandTrace();
        }

        public CommandTraceResponse GetCommandTrace()
        {
            lock (_traceLock)
            {
                return new CommandTraceResponse
                {
                    Recording = _commandEvents != null,
                    Count = _traceEntries.Count,
                    Entries = new List<CommandTraceEntry>(_traceEntries)
                };
            }
        }

        private void StopCommandTraceCore()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_commandEvents != null)
            {
                _commandEvents.BeforeExecute -= OnBeforeExecute;
                _commandEvents.AfterExecute -= OnAfterExecute;
                _commandEvents = null;
            }

            _traceDte = null;
        }

#pragma warning disable VSTHRD010 // RecordCommand checks thread access itself before touching DTE
        private void OnBeforeExecute(string guid, int id, object customIn, object customOut, ref bool cancelDefault)
        {
            RecordCommand("before", guid, id);
        }

        private void OnAfterExecute(string guid, int id, object customIn, object customOut)
        {
            RecordCommand("after", guid, id);
        }
#pragma warning restore VSTHRD010

        private void RecordCommand(string phase, string guid, int id)
        {
            // VS raises CommandEvents on the UI thread, but don't throw from inside a COM event
            // handler if that ever isn't so - just record the entry without resolving its name.
            string name = null;
            DTE2 dte = _traceDte;
            if (dte != null && ThreadHelper.CheckAccess())
            {
#pragma warning disable VSTHRD010 // guarded by ThreadHelper.CheckAccess() above
                name = SafeGet(() => dte.Commands.Item(guid, id).Name);
#pragma warning restore VSTHRD010
            }

            lock (_traceLock)
            {
                if (_traceEntries.Count >= MaxTraceEntries)
                {
                    return;
                }

                _traceEntries.Add(new CommandTraceEntry
                {
                    Phase = phase,
                    Time = DateTime.Now.ToString("HH:mm:ss.fff"),
                    Guid = guid,
                    Id = id,
                    Name = string.IsNullOrEmpty(name) ? null : name
                });
            }
        }

        /// <summary>
        /// GUIDs for Beckhoff.TwinCAT.VS.CDSCmdGuids (internal type in TwinCATPlcControlx64.dll,
        /// decompiled via ilspycmd) - the actual command identifiers the CoDeSys engine's
        /// ICommandManager dispatches on. CDSCmdTools.Exec(Guid) is PUBLIC (only the containing class
        /// is internal), so it's invokable via reflection without needing NonPublic binding - this
        /// lets us drive the exact same command path a real gutter click/menu action would use,
        /// entirely in-process, no GUI needed. UNVERIFIED for anything beyond ToggleBreakpointCommand
        /// as of this writing - confirmed live via cdb/SOS that CDSCmdTools.Exec(Guid) is really what
        /// gets called when a breakpoint is toggled in the editor, and that it's reachable this way.
        /// </summary>
        private static readonly Dictionary<string, Guid> CdsCommandGuids = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase)
        {
            ["ToggleBreakpointCommand"] = new Guid("16992649-CE8C-42ab-8650-1FC941F95AFE"),
            ["NewBreakpointCommand"] = new Guid("48764EE6-13FC-4fbb-9D39-A0ACC26FBF41"),
            ["StepIntoCommand"] = new Guid("12289edb-4f13-400c-9e9d-35aa46946c51"),
            ["StepOverCommand"] = new Guid("0e79e9b0-7516-456f-b201-c056a02c4876"),
            ["StepOutCommand"] = new Guid("417B5C5C-2BB4-4eb6-B19D-4513281BACB0"),
            ["RunToCursorCommand"] = new Guid("3040e1af-a3d0-444f-8905-db5643f7bfbc"),
            ["SetNextStatementCommand"] = new Guid("d7690922-1594-4dfa-8260-8a14213cf7f2"),
            ["ShowCurrentStatementCommand"] = new Guid("0D232328-C966-41a2-9869-B86ED063B225"),
            ["ViewBreakpointsCommand"] = new Guid("8008CD5A-234D-49f6-B2FC-9F6C5D6C87A7"),
            ["ViewCallstackCommand"] = new Guid("E4B1FA4F-62FD-4972-9242-43F6828A3EBB"),
            ["BreakpointsNewDataBreakpointCommand"] = new Guid("a7189c5b-c8da-42c5-8e21-903286a5d471"),
            ["LoginActiveApplicationCommand"] = new Guid("C7A2DCEA-D175-45b1-A85B-4D589BCDBCBE"),
            ["LogoutActiveApplicationCommand"] = new Guid("87CF633B-C70D-4e11-B40A-61BD7008FC78"),
            ["StartActiveApplicationCommand"] = new Guid("b534bc77-e731-47a3-8a5e-93c57ed3e2a2"),
            ["StopActiveApplicationCommand"] = new Guid("fd2ae898-05a5-478c-9b31-20c0c112cab1"),
            ["ResetColdActiveApplicationCommand"] = new Guid("c25ccb8f-a743-4cbb-9ff9-697838f49e62"),
            ["ResetOriginActiveApplicationCommand"] = new Guid("ecc6fbeb-d37f-4171-887b-c07635bb6302"),
        };

        public async Task<CdsCommandResponse> TryExecCdsCommandAsync(string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName) || !CdsCommandGuids.TryGetValue(commandName, out Guid cmdGuid))
            {
                throw new ApiException(
                    $"Unknown command '{commandName}'. Known: {string.Join(", ", CdsCommandGuids.Keys)}",
                    "UNKNOWN_CDS_COMMAND");
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            Assembly plcControlAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "TwinCATPlcControlx64", StringComparison.OrdinalIgnoreCase));
            if (plcControlAssembly == null)
            {
                throw new ApiException(
                    "TwinCATPlcControlx64 assembly is not loaded in this process yet - open any PLC POU first so it gets loaded.",
                    "PLC_CONTROL_ASSEMBLY_NOT_LOADED");
            }

            Type cdsCmdToolsType = plcControlAssembly.GetType("Beckhoff.TwinCAT.VS.CDSCmdTools");
            if (cdsCmdToolsType == null)
            {
                throw new ApiException("Type Beckhoff.TwinCAT.VS.CDSCmdTools not found.", "CDS_TYPE_NOT_FOUND");
            }

            MethodInfo execMethod = cdsCmdToolsType.GetMethod(
                "Exec", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(Guid) }, null);
            if (execMethod == null)
            {
                throw new ApiException("Method CDSCmdTools.Exec(Guid) not found.", "CDS_METHOD_NOT_FOUND");
            }

            try
            {
                execMethod.Invoke(null, new object[] { cmdGuid });
            }
            catch (TargetInvocationException ex)
            {
                throw new ApiException(
                    "CDSCmdTools.Exec threw: " + (ex.InnerException?.Message ?? ex.Message),
                    "CDS_EXEC_FAILED");
            }

            return new CdsCommandResponse { Command = commandName, Guid = cmdGuid.ToString() };
        }

        /// <summary>
        /// Reflects every static field on Beckhoff.TwinCAT.VS.CDSCmdGuids (the source type
        /// CdsCommandGuids above was hand-transcribed from via ilspycmd decompilation) directly at
        /// runtime - no decompilation needed, just enumerate the type's own fields. Lets a caller
        /// discover command names/GUIDs (e.g. for "Open Project from Target", "Open TcTaskDump")
        /// that haven't been manually added to CdsCommandGuids yet, before deciding whether to add
        /// them and invoke via TryExecCdsCommandAsync.
        /// </summary>
        public async Task<CdsCommandListResponse> ListCdsCommandGuidsAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            Assembly plcControlAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "TwinCATPlcControlx64", StringComparison.OrdinalIgnoreCase));
            if (plcControlAssembly == null)
            {
                throw new ApiException(
                    "TwinCATPlcControlx64 assembly is not loaded in this process yet - open any PLC POU first so it gets loaded.",
                    "PLC_CONTROL_ASSEMBLY_NOT_LOADED");
            }

            Type cdsCmdGuidsType = plcControlAssembly.GetType("Beckhoff.TwinCAT.VS.CDSCmdGuids");
            if (cdsCmdGuidsType == null)
            {
                throw new ApiException("Type Beckhoff.TwinCAT.VS.CDSCmdGuids not found.", "CDS_TYPE_NOT_FOUND");
            }

            var response = new CdsCommandListResponse();
            FieldInfo[] fields = cdsCmdGuidsType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            foreach (FieldInfo field in fields)
            {
                if (field.FieldType != typeof(Guid))
                {
                    continue;
                }

                object value = SafeGet(() => field.GetValue(null));
                if (value is Guid g)
                {
                    response.Commands.Add(new CdsCommandEntry { Name = field.Name, Guid = g.ToString() });
                }
            }

            return response;
        }

        /// <summary>
        /// Lists every managed assembly loaded in this devenv process and the file it was loaded from -
        /// the only reliable way to tell which of the side-by-side TwinCAT builds (e.g.
        /// Components\Plc\Build_4026.xx) is actually in use. Process.Modules does not help here: it
        /// omits most managed assemblies (it doesn't even list TCatSysManagerLib). filter matches the
        /// assembly name or location, case-insensitive. Read-only.
        /// </summary>
        public LoadedAssemblyListResponse ListLoadedAssemblies(string filter)
        {
            var response = new LoadedAssemblyListResponse();
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                AssemblyName name = SafeGet(() => assembly.GetName());
                bool isDynamic = assembly.IsDynamic;
                string location = isDynamic ? null : SafeGet(() => assembly.Location);

                if (!string.IsNullOrWhiteSpace(filter)
                    && (name?.Name ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && (location ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                response.Assemblies.Add(new LoadedAssemblyEntry
                {
                    Name = name?.Name,
                    Version = name?.Version?.ToString(),
                    Location = location,
                    IsDynamic = isDynamic,
                    GlobalAssemblyCache = !isDynamic && SafeGet(() => assembly.GlobalAssemblyCache)
                });
            }

            response.Assemblies.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            response.Count = response.Assemblies.Count;
            return response;
        }

        /// <summary>
        /// Lists standard EnvDTE.Commands (VS-level menu/toolbar commands, e.g. "File.OpenProjectFromTarget")
        /// - a DIFFERENT automation surface from CDSCmdGuids above (which is specific to the embedded
        /// CODESYS PLC editor's own command set). Confirmed live: "Open Project from Target"/"Open
        /// TcTaskDump" do NOT appear anywhere in CDSCmdGuids, so they must be plain DTE-level File menu
        /// commands instead - this lists/filters dte.Commands to find their real Name so
        /// ExecuteDteCommandAsync can invoke them by that name.
        /// </summary>
        public async Task<DteCommandListResponse> ListDteCommandsAsync(string filter)
        {
            DTE2 dte = await _sysManagerService.GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var response = new DteCommandListResponse();
            foreach (Command cmd in dte.Commands)
            {
                string name = SafeGet(() => cmd.Name);
                if (name == null)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(filter) && name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                response.Commands.Add(new DteCommandEntry
                {
                    Name = name,
                    LocalizedName = SafeGet(() => cmd.LocalizedName),
                    Id = SafeGet(() => cmd.ID)
                });
            }

            return response;
        }

        /// <summary>Invokes a standard EnvDTE command by its full Name (e.g. "File.OpenProjectFromTarget"),
        /// the same path a menu click takes. Unlike CDSCmdTools.Exec, this can pop a modal dialog if the
        /// command needs interactive input (confirmed live for at least one File-menu Open variant) -
        /// caller should be ready for the REST call to time out waiting for that dialog rather than
        /// assuming failure, and know how to dismiss it (e.g. WM_CLOSE to the dialog's window handle).</summary>
        public async Task<string> ExecuteDteCommandAsync(string commandName, string commandArgs)
        {
            if (string.IsNullOrWhiteSpace(commandName))
            {
                throw new ApiException("commandName is required.", "COMMAND_NAME_REQUIRED");
            }

            DTE2 dte = await _sysManagerService.GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                dte.ExecuteCommand(commandName, commandArgs ?? "");
            }
            catch (Exception ex)
            {
                return "EXCEPTION: " + ex.Message;
            }

            return "OK - no exception thrown";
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
