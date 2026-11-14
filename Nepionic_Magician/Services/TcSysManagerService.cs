using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using TCatSysManagerLib;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// Owns the in-process DTE/ITcSysManager3 reference for the package's lifetime, mirroring the
    /// role of the (buggy, external) PowerShell module's $script:TcDte / $script:TcSysManager
    /// singletons - but obtained directly via Package.GetGlobalService since we already run inside
    /// devenv.exe, with no ROT/COM-moniker connection needed.
    ///
    /// All members that touch DTE/ITcSysManager COM objects must run on the VS main/STA thread
    /// (SwitchToMainThreadAsync), because those objects were created on that thread's STA.
    /// </summary>
    internal sealed class TcSysManagerService
    {
        private DTE2 _dte;
        private ITcSysManager3 _sysManager;

        /// <summary>Re-scans the open solution's projects for one exposing ITcSysManager3 via .Object.</summary>
        private async Task EnsureConnectedAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_sysManager != null && !IsAlive(_sysManager))
            {
                // Stale COM reference - e.g. TwinCAT's Config->Run transition restarted devenv.exe
                // itself (observed in practice for local/UM runtime targets), which silently
                // invalidates any RCW captured before the restart. Drop the cache and rediscover
                // rather than let callers hit a NullReferenceException/COMException.
                _sysManager = null;
                _dte = null;
            }

            if (_dte == null)
            {
                _dte = Package.GetGlobalService(typeof(SDTE)) as DTE2;
            }

            if (_sysManager != null || _dte?.Solution == null)
            {
                return;
            }

            Projects projects = _dte.Solution.Projects;
            if (projects == null)
            {
                return;
            }

            for (int i = 1; i <= projects.Count; i++)
            {
                Project project = projects.Item(i);
                if (project?.Object is ITcSysManager3 sysManager)
                {
                    _sysManager = sysManager;
                    break;
                }
            }
        }

        /// <summary>Cheap, read-only, side-effect-free probe used to detect a disconnected/stale RCW.</summary>
        private static bool IsAlive(ITcSysManager3 sysManager)
        {
            try
            {
                sysManager.GetTargetNetId();
                return true;
            }
            catch
            {
                return false;
            }
        }

        public async Task<SystemStatusResponse> GetStatusAsync()
        {
            await EnsureConnectedAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string amsNetId = null;
            if (_sysManager != null)
            {
                try
                {
                    amsNetId = _sysManager.GetTargetNetId();
                }
                catch
                {
                    // leave null - target may not be reachable yet
                }
            }

            return new SystemStatusResponse
            {
                SolutionLoaded = _dte?.Solution?.IsOpen == true,
                SolutionPath = _dte?.Solution?.FullName,
                TcProjectFound = _sysManager != null,
                AmsNetId = amsNetId,
                IdeVersion = _dte?.Version
            };
        }

        /// <summary>Returns the connected ITcSysManager3, throwing NO_PROJECT if none is loaded.</summary>
        public async Task<ITcSysManager3> GetSysManagerAsync()
        {
            await EnsureConnectedAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_sysManager == null)
            {
                throw new ApiException("No TwinCAT project loaded in the current solution.", "NO_PROJECT");
            }

            return _sysManager;
        }

        public async Task<ITcSmTreeItem> LookupTreeItemAsync(string path)
        {
            ITcSysManager3 sysManager = await GetSysManagerAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem item = sysManager.LookupTreeItem(path);
            if (item == null)
            {
                throw new ApiException($"Tree item not found: {path}", "TREE_ITEM_NOT_FOUND");
            }

            return item;
        }

        /// <summary>Lightweight tree browse - diagnostic/discovery tool for finding correct tree
        /// paths and subtype names empirically instead of guessing (e.g. task call-list wiring).</summary>
        public async Task<TreeNode> GetTreeAsync(string path, int depth)
        {
            ITcSmTreeItem item = await LookupTreeItemAsync(path);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return BuildTreeNode(item, depth);
        }

        /// <summary>Raw ProduceXml(false) dump for ANY resolvable tree path - same diagnostic role as
        /// GetTreeAsync but for full property content instead of just Name/ItemType/children, needed
        /// for investigating item kinds (e.g. TIRT's real-time Task nodes) that don't have a
        /// dedicated typed service method yet.</summary>
        public async Task<string> GetTreeXmlAsync(string path)
        {
            ITcSmTreeItem item = await LookupTreeItemAsync(path);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return item.ProduceXml(false);
        }

        // --- Real-time Tasks (TREEITEMTYPE_TASK=1, TREEITEMTYPE_ADDTASKS=16 for the TIRT container
        // itself) - the REAL task TwinCAT actually schedules, solution/main-project-scoped (System >
        // Real-Time > Tasks), NOT under a specific PLC project - confirmed live: a standalone PLC
        // library project has no TIRT of its own. Distinct from the PLC-side "referenced task"
        // (TcPlcCodeService.CreateTaskAsync) that must be assigned to one of these to actually run -
        // see the comment block in PlcCodeDtos.cs for the full story. Configured via the same
        // _ITcTaskDef COM interface as the PLC-side referenced task, but CycleTime here is in 100ns
        // ticks, not microseconds (confirmed live: the IDE's "47.000 ms" Cycle Ticks field
        // round-tripped as raw CycleTime=470000). vInfo="TwinCAT Task" matches the exact label of the
        // default radio option in the IDE's own "Insert Task" dialog (by analogy with
        // TcProjectService's "Standard PLC Template" vInfo pattern for the same kind of
        // template-name-as-string CreateChild call) - unverified until live-tested. ---

        public async Task<CreateRealTimeTaskResponse> CreateRealTimeTaskAsync(CreateRealTimeTaskRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            uint priority = request.Priority ?? 20;
            if (priority < 1 || priority > 61)
            {
                throw new ApiException("priority must be between 1 and 61.", "INVALID_PRIORITY");
            }

            // CycleTicks is raw and directly maps to CycleTime - confirmed live via the IDE's own
            // Real-Time settings page: Cycle Time (ms) = Cycle Ticks x Base Time (a separate,
            // system-wide setting this API has no visibility into and doesn't compute against), valid
            // range 1-65535.
            uint cycleTicks = request.CycleTicks ?? 1000;
            if (cycleTicks < 1 || cycleTicks > 65535)
            {
                throw new ApiException("cycleTicks must be between 1 and 65535.", "INVALID_CYCLE_TICKS");
            }

            ITcSmTreeItem tirt = await LookupTreeItemAsync("TIRT");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem newItem;
            try
            {
                newItem = tirt.CreateChild(request.Name, 1 /* TREEITEMTYPE_TASK */, "", "TwinCAT Task");
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to create real-time task: " + ex.Message, "TASK_CREATE_FAILED");
            }

            if (newItem is _ITcTaskDef taskDef)
            {
                taskDef.Priority = priority;
                taskDef.CycleTime = cycleTicks;
            }

            await SaveActiveProjectAsync();

            return new CreateRealTimeTaskResponse
            {
                Name = request.Name,
                Path = SafeGet(() => newItem.PathName),
                CycleTicks = cycleTicks,
                Priority = priority
            };
        }

        public async Task<RealTimeTaskListResponse> ListRealTimeTasksAsync()
        {
            ITcSmTreeItem tirt = await LookupTreeItemAsync("TIRT");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var names = new List<string>();
            for (int i = 1; i <= tirt.ChildCount; i++)
            {
                names.Add(tirt.Child[i].Name);
            }

            return new RealTimeTaskListResponse { Names = names };
        }

        private async Task<ITcSmTreeItem> ResolveRealTimeTaskAsync(string name)
        {
            ITcSmTreeItem tirt = await LookupTreeItemAsync("TIRT");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            for (int i = 1; i <= tirt.ChildCount; i++)
            {
                ITcSmTreeItem child = tirt.Child[i];
                if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return child;
                }
            }

            throw new ApiException($"Real-time task '{name}' not found under TIRT.", "TASK_NOT_FOUND");
        }

        public async Task<RealTimeTaskResponse> GetRealTimeTaskAsync(string name)
        {
            ITcSmTreeItem item = await ResolveRealTimeTaskAsync(name);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var response = new RealTimeTaskResponse { Name = name, Path = SafeGet(() => item.PathName) };
            if (item is _ITcTaskDef taskDef)
            {
                response.Priority = taskDef.Priority;
                response.CycleTicks = taskDef.CycleTime;
            }

            return response;
        }

        public async Task<RealTimeTaskResponse> UpdateRealTimeTaskAsync(string name, UpdateRealTimeTaskRequest request)
        {
            ITcSmTreeItem item = await ResolveRealTimeTaskAsync(name);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!(item is _ITcTaskDef taskDef))
            {
                throw new ApiException($"'{name}' is not a task definition.", "NOT_A_TASK");
            }

            if (request.Priority.HasValue)
            {
                if (request.Priority.Value < 1 || request.Priority.Value > 61)
                {
                    throw new ApiException("priority must be between 1 and 61.", "INVALID_PRIORITY");
                }

                taskDef.Priority = request.Priority.Value;
            }

            if (request.CycleTicks.HasValue)
            {
                if (request.CycleTicks.Value < 1 || request.CycleTicks.Value > 65535)
                {
                    throw new ApiException("cycleTicks must be between 1 and 65535.", "INVALID_CYCLE_TICKS");
                }

                taskDef.CycleTime = request.CycleTicks.Value;
            }

            await SaveActiveProjectAsync();

            return new RealTimeTaskResponse
            {
                Name = name,
                Path = SafeGet(() => item.PathName),
                Priority = taskDef.Priority,
                CycleTicks = taskDef.CycleTime
            };
        }

        public async Task<DeleteRealTimeTaskResponse> DeleteRealTimeTaskAsync(string name)
        {
            ITcSmTreeItem tirt = await LookupTreeItemAsync("TIRT");
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                tirt.DeleteChild(name);
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to delete real-time task: " + ex.Message, "TASK_DELETE_FAILED");
            }

            await SaveActiveProjectAsync();

            return new DeleteRealTimeTaskResponse { Name = name, Deleted = true };
        }

        private static TreeNode BuildTreeNode(ITcSmTreeItem item, int depth)
        {
            var node = new TreeNode
            {
                Name = SafeGet(() => item.Name),
                PathName = SafeGet(() => item.PathName),
                ItemType = SafeGet(() => item.ItemType),
                ItemSubTypeName = SafeGet(() => item.ItemSubTypeName)
            };

            if (depth > 0)
            {
                int childCount = SafeGet(() => item.ChildCount);
                for (int i = 1; i <= childCount; i++)
                {
                    ITcSmTreeItem child = SafeGet(() => item.Child[i]);
                    if (child != null)
                    {
                        node.Children.Add(BuildTreeNode(child, depth - 1));
                    }
                }
            }

            return node;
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
        /// ITcSmTreeItem.Name has a public setter (confirmed via reflection over TCatSysManagerLib) -
        /// this is the same rename path the Solution Explorer "Rename" context-menu item drives.
        /// </summary>
        public async Task<RenameTreeItemResponse> RenameTreeItemAsync(string path, string newName)
        {
            if (string.IsNullOrWhiteSpace(newName))
            {
                throw new ApiException("Body field 'name' is required.", "NAME_REQUIRED");
            }

            ITcSmTreeItem item = await LookupTreeItemAsync(path);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string oldName = item.Name;
            try
            {
                item.Name = newName;
            }
            catch (Exception ex)
            {
                throw new ApiException("Rename failed: " + ex.Message, "RENAME_FAILED");
            }

            await SaveActiveProjectAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            return new RenameTreeItemResponse
            {
                PathName = item.PathName,
                OldName = oldName,
                NewName = newName
            };
        }

        /// <summary>
        /// ITcSmTreeItem has no direct "move"/reparent method - built on the file-based Export/Import
        /// pair instead (real, public method signatures confirmed via reflection over
        /// TCatSysManagerLib; NOT confirmed to be what the UI's own drag-drop/cut-paste calls
        /// internally - that implementation is native COM code, not a decompilable managed assembly).
        ///
        /// Two behaviors were only discovered by a live failure, at the cost of destroying a test
        /// project's Task item - DeleteChild deletes the backing file on disk IMMEDIATELY, not merely
        /// in-memory pending a project Save, so it is not safe to delete-before-confirming-import as
        /// the first version of this method did. Order here is deliberately import-into-destination
        /// FIRST, and only delete from source if that succeeded - if ImportChild throws, the original
        /// item is untouched. Also: ImportChild's bstrName parameter must be "" (empty) for at least a
        /// PLCTASK item - passing the item's own name back throws "Cannot change imported child name.
        /// Please specify without childName!"; the imported item keeps whatever name is embedded in
        /// the export.
        /// </summary>
        public async Task<MoveTreeItemResponse> MoveTreeItemAsync(string sourcePath, string destParentPath)
        {
            ITcSmTreeItem source = await LookupTreeItemAsync(sourcePath);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            ITcSmTreeItem sourceParent = source.Parent;
            if (sourceParent == null)
            {
                throw new ApiException("Source item has no parent to move it out of.", "NO_PARENT");
            }

            ITcSmTreeItem destParent = await LookupTreeItemAsync(destParentPath);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // ExportChild rejects a plain ".xti" filename for at least a PLCTASK item with "doesn't
            // specify a zip archive!" - it expects a zip-container extension. Untested whether this
            // is universal across all item types or task-specific.
            string itemName = source.Name;
            string tempFile = Path.Combine(Path.GetTempPath(), $"{itemName}_{Guid.NewGuid():N}.zip");

            try
            {
                sourceParent.ExportChild(itemName, tempFile);

                ITcSmTreeItem newItem = destParent.ImportChild(tempFile, "", true, "");
                if (newItem == null)
                {
                    throw new ApiException($"Import into '{destParentPath}' returned no item.", "MOVE_FAILED");
                }

                // Only reached if the import above succeeded - the original is never removed on a failed move.
                sourceParent.DeleteChild(itemName);

                await SaveActiveProjectAsync();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                return new MoveTreeItemResponse
                {
                    OldPathName = sourcePath,
                    NewPathName = newItem.PathName
                };
            }
            catch (ApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ApiException("Move failed: " + ex.Message, "MOVE_FAILED");
            }
            finally
            {
                try
                {
                    if (File.Exists(tempFile))
                    {
                        File.Delete(tempFile);
                    }
                }
                catch
                {
                    // best-effort cleanup
                }
            }
        }

        public async Task<string> GetTargetNetIdAsync()
        {
            ITcSysManager3 sysManager = await GetSysManagerAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return sysManager.GetTargetNetId();
        }

        /// <summary>
        /// Saves every project in the solution to disk. Real bug discovered empirically: POU/GVL/DUT
        /// creates and edits via ITcSmTreeItem.CreateChild/ITcPlcDeclaration only change in-memory
        /// state - unlike TcProjectService.CreateSolutionAsync (which already calls Project.Save()),
        /// nothing in TcPlcCodeService was persisting changes to disk. A devenv restart (which
        /// happens routinely - e.g. after /solution/activate, or just relaunching the IDE) silently
        /// discards anything created since the last save. Call this after every mutating POU/GVL/DUT
        /// operation.
        /// </summary>
        public async Task SaveActiveProjectAsync()
        {
            await EnsureConnectedAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            Projects projects = _dte?.Solution?.Projects;
            if (projects == null)
            {
                return;
            }

            for (int i = 1; i <= projects.Count; i++)
            {
                try
                {
                    projects.Item(i).Save();
                }
                catch
                {
                    // best-effort - a save failure here shouldn't take down the calling operation
                }
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_CLOSE = 0x0010;

        /// <summary>
        /// Closes the IDE the same way its window close button does: WM_CLOSE posted to the main
        /// window, so VS runs its normal shutdown (solution close, package teardown). Saves first
        /// (File.SaveAll plus each top-level project, like SaveActiveProjectAsync); if anything is
        /// still unsaved afterwards the close is refused, since VS would otherwise sit on a save
        /// prompt nobody can answer. The message is posted after a short delay so this request's
        /// response goes out first.
        /// </summary>
        public async Task<CloseIdeResponse> CloseIdeAsync(bool saveAll)
        {
            DTE2 dte = await GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (saveAll)
            {
                try
                {
                    dte.ExecuteCommand("File.SaveAll");
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    // File.SaveAll is unavailable when there's nothing it can act on - not an error.
                }

                await SaveActiveProjectAsync();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            }

            // VS's close prompt also lists the .sln and project-level files (seen live: .sln, .tspproj,
            // .xti), none of which are in dte.Documents - so check the solution and projects too.
            Solution solution = dte.Solution;
            if (saveAll && solution != null && !string.IsNullOrEmpty(SafeGet(() => solution.FullName)) && !SafeGet(() => solution.Saved))
            {
                try
                {
                    solution.SaveAs(solution.FullName);
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    // reported below as still unsaved
                }
            }

            var unsaved = new List<string>();
            foreach (Document document in dte.Documents)
            {
                if (!SafeGet(() => document.Saved))
                {
                    unsaved.Add(SafeGet(() => document.FullName) ?? SafeGet(() => document.Name));
                }
            }

            if (solution != null && !string.IsNullOrEmpty(SafeGet(() => solution.FullName)) && !SafeGet(() => solution.Saved))
            {
                unsaved.Add(solution.FullName);
            }

            Projects projects = solution?.Projects;
            if (projects != null)
            {
                for (int i = 1; i <= projects.Count; i++)
                {
                    Project project = projects.Item(i);
                    if (SafeGet(() => project.Object) is ITcSysManager3 && !SafeGet(() => project.Saved))
                    {
                        unsaved.Add(SafeGet(() => project.UniqueName));
                    }
                }
            }

            if (unsaved.Count > 0)
            {
                throw new ApiException(
                    "Not closing: unsaved items remain (" + string.Join(", ", unsaved) + ").",
                    "UNSAVED_DOCUMENTS",
                    unsaved);
            }

            IntPtr mainWindow = dte.MainWindow.HWnd;
            int processId = System.Diagnostics.Process.GetCurrentProcess().Id;

            _ = Task.Run(async () =>
            {
                await Task.Delay(500);
                PostMessage(mainWindow, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            });

            return new CloseIdeResponse
            {
                Closing = true,
                ProcessId = processId,
                Message = "Saved; closing the IDE (WM_CLOSE to the main window, as the close button does)."
            };
        }

        /// <summary>
        /// What is running: build provenance stamped in by the NepionicBuildInfo MSBuild target (git
        /// commit/branch/dirty, build time, configuration), the VSIX version, and the host IDE.
        /// </summary>
        public async Task<VersionResponse> GetVersionAsync(int port)
        {
            System.Reflection.Assembly assembly = typeof(TcSysManagerService).Assembly;
            var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (System.Reflection.AssemblyMetadataAttribute attribute in assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false))
            {
                metadata[attribute.Key] = attribute.Value;
            }

            string Meta(string key) => metadata.TryGetValue(key, out string value) && !string.IsNullOrWhiteSpace(value) ? value : null;

            var process = System.Diagnostics.Process.GetCurrentProcess();
            string commandLine = Environment.CommandLine ?? "";

            string plcBuild = null;
            foreach (System.Reflection.Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(loaded.GetName().Name, "TwinCATPlcControlx64", StringComparison.OrdinalIgnoreCase))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(SafeGet(() => loaded.Location) ?? "", @"\\Components\\Plc\\(Build_[^\\]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    plcBuild = match.Success ? match.Groups[1].Value : null;
                    break;
                }
            }

            string hostVersion = null;
            try
            {
                DTE2 dte = await GetDteAsync();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                hostVersion = SafeGet(() => dte.Version);
            }
            catch (ApiException)
            {
                // no DTE yet - leave the host version empty
            }

            bool? dirty = null;
            if (bool.TryParse(Meta("GitDirty"), out bool parsedDirty))
            {
                dirty = parsedDirty;
            }

            return new VersionResponse
            {
                Name = "Nepionic_Magician",
                ExtensionVersion = ReadVsixVersion(assembly),
                AssemblyVersion = assembly.GetName().Version?.ToString(),
                GitCommit = Meta("GitCommit"),
                GitBranch = Meta("GitBranch"),
                GitDirty = dirty,
                BuildTimeUtc = Meta("BuildTimeUtc"),
                BuildConfiguration = Meta("BuildConfiguration"),
                AssemblyPath = SafeGet(() => assembly.Location),
                HostProcess = process.ProcessName,
                HostPath = SafeGet(() => process.MainModule?.FileName),
                HostVersion = hostVersion,
                ExperimentalInstance = commandLine.IndexOf("/rootsuffix", StringComparison.OrdinalIgnoreCase) >= 0,
                TwinCatPlcBuild = plcBuild,
                Port = port,
                ApiPrefix = Options.ServerOptions.ApiPrefix
            };
        }

        /// <summary>The Identity Version from the extension.vsixmanifest deployed next to the assembly.</summary>
        private static string ReadVsixVersion(System.Reflection.Assembly assembly)
        {
            try
            {
                string manifest = Path.Combine(Path.GetDirectoryName(assembly.Location), "extension.vsixmanifest");
                if (!File.Exists(manifest))
                {
                    return null;
                }

                System.Xml.Linq.XDocument doc = System.Xml.Linq.XDocument.Load(manifest);
                foreach (System.Xml.Linq.XElement element in doc.Descendants())
                {
                    if (element.Name.LocalName == "Identity")
                    {
                        return (string)element.Attribute("Version");
                    }
                }
            }
            catch
            {
                // unreadable manifest - report no version rather than fail
            }

            return null;
        }

        public async Task SetTargetNetIdAsync(string amsNetId)
        {
            ITcSysManager3 sysManager = await GetSysManagerAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                sysManager.SetTargetNetId(amsNetId);
            }
            catch (System.Exception ex)
            {
                throw new ApiException("Failed to set target AmsNetId: " + ex.Message, "SET_TARGET_FAILED");
            }
        }

        /// <summary>Raw DTE2 access for operations that must run before any TwinCAT project exists
        /// yet (e.g. creating a brand-new solution) - nothing to LookupTreeItem against.</summary>
        public async Task<DTE2> GetDteAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte == null)
            {
                _dte = Package.GetGlobalService(typeof(SDTE)) as DTE2;
            }

            if (_dte == null)
            {
                throw new ApiException("Could not obtain the DTE service.", "DTE_UNAVAILABLE");
            }

            return _dte;
        }

        /// <summary>
        /// Activates a TwinCAT project's configuration on its target (ITcSysManager.ActivateConfiguration),
        /// optionally restarting TwinCAT into Run (StartRestartTwinCAT). Activation is per TwinCAT
        /// project (.tsproj) - each has its own target. Verified live against UmRT_Default: activation
        /// alone rewrites the target's Boot\CurrentConfig.* and leaves the running system untouched (Run,
        /// PLC kept running); with restart, TwinCAT restarts (state unreadable for a few seconds) and the
        /// PLC restarts from its boot project (variables re-initialised); devenv survived both, and no
        /// dialog appeared. With restart, waits for the target to go down and come back to Run.
        /// A standalone PLC project (.tspproj) has no target and is refused.
        /// </summary>
        public async Task<ActivateConfigurationResponse> ActivateConfigurationAsync(ActivateConfigurationRequest request)
        {
            bool restart = request.Restart ?? request.Force;
            KeyValuePair<IVsHierarchy, HierarchyProjectInfo> project;
            if (string.IsNullOrWhiteSpace(request.Project))
            {
                project = (await EnumerateProjectHierarchiesAsync()).Find(p => p.Value.Kind == "tsproj");
                if (project.Key == null)
                {
                    throw new ApiException("No TwinCAT project (.tsproj) in the solution.", "NO_PROJECT");
                }
            }
            else
            {
                project = await ResolveProjectAsync(request.Project);
            }

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            if (project.Value.Kind != "tsproj")
            {
                throw new ApiException(
                    $"'{project.Value.UniqueName}' is a .{project.Value.Kind}, not a TwinCAT project (.tsproj) - only a TwinCAT project has a target to activate.",
                    "ACTIVATION_NOT_SUPPORTED");
            }

            if (!(GetHierarchyProperty(project.Key, (int)__VSHPROPID.VSHPROPID_ExtObject) is Project dteProject)
                || !(SafeGet(() => dteProject.Object) is ITcSysManager3 sysManager))
            {
                throw new ApiException($"Could not get the TwinCAT System Manager for '{project.Value.UniqueName}'.", "NO_PROJECT");
            }

            string netId = SafeGet(() => sysManager.GetTargetNetId());

            try
            {
                sysManager.ActivateConfiguration();
            }
            catch (System.Exception ex)
            {
                throw new ApiException("Activation failed: " + ex.Message, "ACTIVATION_FAILED");
            }

            if (restart)
            {
                try
                {
                    sysManager.StartRestartTwinCAT();
                }
                catch (System.Exception ex)
                {
                    throw new ApiException("Configuration activated but restart into Run failed: " + ex.Message, "RESTART_FAILED");
                }
            }

            string state;
            if (restart)
            {
                int timeoutSeconds = request.TimeoutSeconds > 0 ? request.TimeoutSeconds.Value : 60;
                var watch = System.Diagnostics.Stopwatch.StartNew();

                // StartRestartTwinCAT returns as soon as the restart is requested, so a Run read straight
                // away can still be the old system - first wait (briefly) to see it go down.
                do
                {
                    state = await ReadSystemStateAsync(netId);
                    if (state != "Run")
                    {
                        break;
                    }

                    await Task.Delay(250);
                }
                while (watch.Elapsed < TimeSpan.FromSeconds(5));

                while (state != "Run" && watch.Elapsed < TimeSpan.FromSeconds(timeoutSeconds))
                {
                    await Task.Delay(1000);
                    state = await ReadSystemStateAsync(netId);
                }
            }
            else
            {
                state = await ReadSystemStateAsync(netId);
            }

            return new ActivateConfigurationResponse
            {
                Activated = true,
                Restarted = restart,
                Project = project.Value.UniqueName,
                TargetNetId = netId,
                SystemState = state ?? "Unreachable",
                Message = restart
                    ? (state == "Run" ? "Configuration activated; TwinCAT restarted and is back in Run." : "Configuration activated and restart requested, but the target did not report Run within the timeout.")
                    : "Configuration activated (written to the target). It takes effect when TwinCAT restarts - pass restart:true to restart now."
            };
        }

        /// <summary>Target system state (ADS port 10000) on a short-lived connection, off the UI thread; null if unreachable (e.g. mid-restart).</summary>
        private static Task<string> ReadSystemStateAsync(string netId)
        {
            return Task.Run(() =>
            {
                try
                {
                    using (var client = new TwinCAT.Ads.AdsClient())
                    {
                        client.Timeout = 2000;
                        client.Connect(netId, 10000);
                        return client.ReadState().AdsState.ToString();
                    }
                }
                catch
                {
                    return (string)null;
                }
            });
        }

        /// <summary>
        /// Resolves a PLC project *instance* node by name - a direct TIPC child of ANY
        /// ITcSysManager3-backed VS project in the solution, not just the cached "primary" one
        /// (_sysManager/EnsureConnectedAsync). CORRECTED after live testing: a standalone PLC library
        /// project added via File > New Project > TwinCAT PLC Project (e.g. "SomeLibrary" containing
        /// "SomeFunkyLibrary") is itself a full ITcSysManager3-backed project (.tspproj, minimal - PLC
        /// only, no I/O config) with its own TIPC, NOT a bare ITcSmTreeItem as originally hypothesized
        /// (confirmed via GET /solution/projects: objectTypeName came back "ITcSysManager3", same as
        /// the main .tsproj). So a solution can have multiple ITcSysManager3 projects, each with its
        /// own TIPC, and PLC-project name lookup must search all of them. A blank name falls back to
        /// the first instance found across all managers, for internal single-project callers; HTTP
        /// callers always supply an explicit name (required path segment on
        /// /solution/projects/plc/{name}/...).
        /// </summary>
        public async Task<ITcSmTreeItem> LookupPlcInstanceAsync(string plcName)
        {
            List<ITcSysManager3> sysManagers = await GetAllSysManagersAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            foreach (ITcSysManager3 sysManager in sysManagers)
            {
                ITcSmTreeItem tipc;
                try
                {
                    tipc = sysManager.LookupTreeItem("TIPC");
                }
                catch
                {
                    continue;
                }

                if (tipc == null || tipc.ChildCount < 1)
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(plcName))
                {
                    return tipc.Child[1];
                }

                for (int i = 1; i <= tipc.ChildCount; i++)
                {
                    ITcSmTreeItem child = tipc.Child[i];
                    if (string.Equals(child.Name, plcName, StringComparison.OrdinalIgnoreCase))
                    {
                        return child;
                    }
                }
            }

            throw new ApiException(
                string.IsNullOrWhiteSpace(plcName) ? "No PLC project found in the solution." : $"PLC project not found: {plcName}",
                "PLC_PROJECT_NOT_FOUND");
        }

        /// <summary>Every ITcSysManager3-backed VS project in the solution (there can be more than one - see LookupPlcInstanceAsync).</summary>
        private async Task<List<ITcSysManager3>> GetAllSysManagersAsync()
        {
            DTE2 dte = await GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var result = new List<ITcSysManager3>();
            Projects projects = dte.Solution?.Projects;
            if (projects == null)
            {
                return result;
            }

            for (int i = 1; i <= projects.Count; i++)
            {
                Project project = projects.Item(i);
                if (SafeGet(() => project.Object) is ITcSysManager3 sysManager)
                {
                    result.Add(sysManager);
                }
            }

            return result;
        }

        /// <summary>
        /// Derives the on-disk .plcproj path for a PLC project instance by name: the owning VS
        /// project's directory, joined with "&lt;plcName&gt;\&lt;plcName&gt;.plcproj" - the convention
        /// observed for both a nested PLC project (MagicianAutoTest2\MagicianAutoTest2_Plc\
        /// MagicianAutoTest2_Plc.plcproj) and a standalone one (SomeLibrary\SomeFunkyLibrary\
        /// SomeFunkyLibrary.plcproj, where the containing VS project's own name - "SomeLibrary" -
        /// differs from the PLC project name). Used only for the handful of metadata fields
        /// (Placeholder/VirtualLibrary) that have no COM-exposed path - see TcPlcCodeService.
        /// </summary>
        public async Task<string> GetPlcProjectFilePathAsync(string plcName)
        {
            DTE2 dte = await GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            Projects projects = dte.Solution?.Projects;
            if (projects == null)
            {
                return null;
            }

            for (int i = 1; i <= projects.Count; i++)
            {
                Project project = projects.Item(i);
                if (!(SafeGet(() => project.Object) is ITcSysManager3 sysManager))
                {
                    continue;
                }

                ITcSmTreeItem tipc;
                try
                {
                    tipc = sysManager.LookupTreeItem("TIPC");
                }
                catch
                {
                    continue;
                }

                if (tipc == null)
                {
                    continue;
                }

                for (int j = 1; j <= tipc.ChildCount; j++)
                {
                    if (!string.Equals(tipc.Child[j].Name, plcName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string projectFullName = SafeGet(() => project.FullName);
                    if (string.IsNullOrEmpty(projectFullName))
                    {
                        return null;
                    }

                    string projectDir = Path.GetDirectoryName(projectFullName);
                    return Path.Combine(projectDir, plcName, plcName + ".plcproj");
                }
            }

            return null;
        }

        /// <summary>Names of every VS Output window pane (Build, Debug, General, any extension-added pane, etc).</summary>
        public async Task<List<string>> ListOutputPanesAsync()
        {
            DTE2 dte = await GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var names = new List<string>();
            OutputWindowPanes panes = dte.ToolWindows.OutputWindow.OutputWindowPanes;
            for (int i = 1; i <= panes.Count; i++)
            {
                names.Add(panes.Item(i).Name);
            }

            return names;
        }

        /// <summary>Full text content of a named Output window pane (e.g. "Build") - lets a caller see
        /// build/deploy diagnostics the same way a human watching the IDE would, without needing to
        /// screenshot or otherwise reach outside the extension.</summary>
        public async Task<string> GetOutputPaneTextAsync(string paneName)
        {
            DTE2 dte = await GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            OutputWindowPanes panes = dte.ToolWindows.OutputWindow.OutputWindowPanes;
            OutputWindowPane pane = null;
            for (int i = 1; i <= panes.Count; i++)
            {
                OutputWindowPane candidate = panes.Item(i);
                if (string.Equals(candidate.Name, paneName, StringComparison.OrdinalIgnoreCase))
                {
                    pane = candidate;
                    break;
                }
            }

            if (pane == null)
            {
                throw new ApiException($"Output pane not found: {paneName}", "OUTPUT_PANE_NOT_FOUND");
            }

            TextDocument doc = pane.TextDocument;
            EditPoint startPoint = doc.StartPoint.CreateEditPoint();
            return startPoint.GetText(doc.EndPoint);
        }

        /// <summary>
        /// Every project VS's solution service knows about, INCLUDING nested ones (IVsSolution
        /// GetProjectEnum with EPF_ALLPROJECTS) - DTE's Solution.Projects only sees the top level
        /// (the .tsproj/.tspproj entries in the .sln), not the PLC projects TwinCAT nests under them
        /// via .xti files. Every entry here is individually addressable by VS's solution build
        /// manager (see TcBuildService). Read-only.
        /// </summary>
        public async Task<HierarchyProjectListResponse> GetHierarchyProjectsAsync()
        {
            List<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>> projects = await EnumerateProjectHierarchiesAsync();

            var response = new HierarchyProjectListResponse();
            foreach (KeyValuePair<IVsHierarchy, HierarchyProjectInfo> entry in projects)
            {
                response.Projects.Add(entry.Value);
            }

            response.Count = response.Projects.Count;
            return response;
        }

        /// <summary>Main-thread result: each project's live IVsHierarchy paired with its description.</summary>
        public async Task<List<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>>> EnumerateProjectHierarchiesAsync()
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var solution = Package.GetGlobalService(typeof(SVsSolution)) as IVsSolution;
            var buildManager = Package.GetGlobalService(typeof(SVsSolutionBuildManager)) as IVsSolutionBuildManager;
            if (solution == null)
            {
                throw new ApiException("Could not obtain the IVsSolution service.", "SOLUTION_SERVICE_UNAVAILABLE");
            }

            var result = new List<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>>();
            Guid ignored = Guid.Empty;
            if (solution.GetProjectEnum((uint)__VSENUMPROJFLAGS.EPF_ALLPROJECTS, ref ignored, out IEnumHierarchies enumerator) != VSConstants.S_OK
                || enumerator == null)
            {
                return result;
            }

            var hierarchies = new IVsHierarchy[1];
            while (enumerator.Next(1, hierarchies, out uint fetched) == VSConstants.S_OK && fetched == 1)
            {
                IVsHierarchy hierarchy = hierarchies[0];
                result.Add(new KeyValuePair<IVsHierarchy, HierarchyProjectInfo>(hierarchy, DescribeHierarchy(solution, buildManager, hierarchy)));
            }

            return result;
        }

        /// <summary>
        /// Resolves a project by GUID (with or without braces), IVsSolution unique name, or a name that
        /// matches exactly one project - names are not unique (the solution and a project can share
        /// one; so can PLC projects in different TwinCAT projects), so an ambiguous name is rejected
        /// with the candidates instead of guessed. Shared by the build and activation endpoints.
        /// </summary>
        public async Task<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>> ResolveProjectAsync(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new ApiException("Project id is required (GUID, unique name, or unambiguous name).", "PROJECT_ID_REQUIRED");
            }

            List<KeyValuePair<IVsHierarchy, HierarchyProjectInfo>> projects = await EnumerateProjectHierarchiesAsync();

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

        internal static HierarchyProjectInfo DescribeHierarchy(IVsSolution solution, IVsSolutionBuildManager buildManager, IVsHierarchy hierarchy)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var info = new HierarchyProjectInfo
            {
                Name = GetHierarchyProperty(hierarchy, (int)__VSHPROPID.VSHPROPID_Name) as string
            };

            if (solution.GetUniqueNameOfProject(hierarchy, out string uniqueName) == VSConstants.S_OK)
            {
                info.UniqueName = uniqueName;
            }

            if (hierarchy is IVsProject project
                && project.GetMkDocument((uint)VSConstants.VSITEMID.Root, out string projectFile) == VSConstants.S_OK)
            {
                info.ProjectFile = projectFile;
            }

            string extension = Path.GetExtension(info.ProjectFile ?? info.UniqueName ?? "");
            info.Kind = string.IsNullOrEmpty(extension) ? null : extension.TrimStart('.').ToLowerInvariant();

            if (hierarchy.GetGuidProperty((uint)VSConstants.VSITEMID.Root, (int)__VSHPROPID.VSHPROPID_TypeGuid, out Guid typeGuid) == VSConstants.S_OK)
            {
                info.TypeGuid = typeGuid.ToString("B");
            }

            info.ProjectGuid = GetProjectIdGuid(hierarchy);

            if (GetHierarchyProperty(hierarchy, (int)__VSHPROPID.VSHPROPID_ParentHierarchy) is IVsHierarchy parent)
            {
                info.ParentName = GetHierarchyProperty(parent, (int)__VSHPROPID.VSHPROPID_Name) as string;

                // The solution's own root hierarchy implements IVsSolution; projects don't.
                if (parent is IVsSolution)
                {
                    info.ParentIsSolution = true;
                    if (solution.GetSolutionInfo(out _, out string solutionFile, out _) == VSConstants.S_OK)
                    {
                        info.ParentUniqueName = solutionFile;
                    }
                }
                else
                {
                    if (solution.GetUniqueNameOfProject(parent, out string parentUniqueName) == VSConstants.S_OK)
                    {
                        info.ParentUniqueName = parentUniqueName;
                    }

                    info.ParentGuid = GetProjectIdGuid(parent);
                }
            }

            if (buildManager != null)
            {
                var activeCfg = new IVsProjectCfg[1];
                if (buildManager.FindActiveProjectCfg(IntPtr.Zero, IntPtr.Zero, hierarchy, activeCfg) == VSConstants.S_OK
                    && activeCfg[0] != null)
                {
                    if (activeCfg[0].get_DisplayName(out string cfgName) == VSConstants.S_OK)
                    {
                        info.ActiveConfiguration = cfgName;
                    }

                    info.Buildable = activeCfg[0].get_BuildableProjectCfg(out IVsBuildableProjectCfg buildable) == VSConstants.S_OK
                        && buildable != null;
                }
            }

            info.ObjectTypeName = DescribeProjectObject(
                (GetHierarchyProperty(hierarchy, (int)__VSHPROPID.VSHPROPID_ExtObject) as Project) is Project dteProject
                    ? SafeGet(() => dteProject.Object)
                    : null);

            return info;
        }

        internal static string GetProjectIdGuid(IVsHierarchy hierarchy)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                return hierarchy.GetGuidProperty((uint)VSConstants.VSITEMID.Root, (int)__VSHPROPID.VSHPROPID_ProjectIDGuid, out Guid guid) == VSConstants.S_OK
                    ? guid.ToString("B")
                    : null;
            }
            catch
            {
                return null;
            }
        }

        private static object GetHierarchyProperty(IVsHierarchy hierarchy, int propId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                return hierarchy.GetProperty((uint)VSConstants.VSITEMID.Root, propId, out object value) == VSConstants.S_OK ? value : null;
            }
            catch
            {
                return null;
            }
        }

        private static string DescribeProjectObject(object obj)
        {
            if (obj == null)
            {
                return null;
            }

            var matches = new List<string>();
            if (obj is ITcSysManager3) matches.Add("ITcSysManager3");
            if (obj is ITcSmTreeItem) matches.Add("ITcSmTreeItem");
            if (obj is ITcPlcIECProject) matches.Add("ITcPlcIECProject");
            if (obj is ITcPlcProject) matches.Add("ITcPlcProject");
            if (obj is ITcPlcOnline) matches.Add("ITcPlcOnline");

            return matches.Count > 0 ? string.Join(",", matches) : obj.GetType().FullName;
        }

        /// <summary>
        /// Resolves the "&lt;name&gt; Project" node beneath a PLC instance - the node that actually
        /// implements ITcPlcOnline/ITcPlcProject and parents POUs/GVLs/DUTs. Previously duplicated
        /// (with an identical LookupChild+enumeration-fallback body) in both TcPlcService and
        /// TcPlcCodeService; centralized here so there's one place that knows this tree shape.
        /// </summary>
        public async Task<ITcSmTreeItem> LookupPlcProjectNodeAsync(string plcName)
        {
            ITcSmTreeItem plcInstance = await LookupPlcInstanceAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string instanceName = plcInstance.Name;
            ITcSmTreeItem projectItem = plcInstance.LookupChild(instanceName + " Project");
            if (projectItem == null)
            {
                for (int i = 1; i <= plcInstance.ChildCount; i++)
                {
                    ITcSmTreeItem child = plcInstance.Child[i];
                    if (child.Name.IndexOf("Project", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        projectItem = child;
                        break;
                    }
                }
            }

            if (projectItem == null)
            {
                throw new ApiException($"Could not find PLC project node under '{plcInstance.PathName}'.", "PLC_PROJECT_NOT_FOUND");
            }

            return projectItem;
        }

        /// <summary>
        /// Plain names of every PLC project instance - TIPC children of every ITcSysManager3-backed
        /// VS project in the solution (the main TwinCAT XAE project AND any standalone PLC library
        /// projects like "SomeLibrary") - backs GET /solution/projects/plc.
        /// </summary>
        public async Task<List<string>> ListPlcProjectNamesAsync()
        {
            var names = new List<string>();
            List<ITcSysManager3> sysManagers = await GetAllSysManagersAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            foreach (ITcSysManager3 sysManager in sysManagers)
            {
                ITcSmTreeItem tipc;
                try
                {
                    tipc = sysManager.LookupTreeItem("TIPC");
                }
                catch
                {
                    continue;
                }

                if (tipc == null)
                {
                    continue;
                }

                for (int i = 1; i <= tipc.ChildCount; i++)
                {
                    string name = tipc.Child[i].Name;
                    if (!names.Exists(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    {
                        names.Add(name);
                    }
                }
            }

            return names;
        }

        /// <summary>
        /// Captures the Description of every item currently in the Error List, so a caller can build
        /// something (see TcBuildService) and then pass this snapshot to DescribeBuildResultAsync to
        /// report only what's new - the Error List also accumulates unrelated, non-build entries (e.g.
        /// TwinCAT system/license messages) that can't be cleared. Must be called before the build starts.
        /// </summary>
        public async Task<HashSet<string>> CaptureErrorSnapshotAsync()
        {
            await EnsureConnectedAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return SnapshotErrorDescriptions();
        }

        /// <summary>
        /// Reads the current Error List (minus a pre-build snapshot) into a BuildResponse without
        /// triggering a build - used by TcBuildService after the build manager reports completion.
        /// </summary>
        public async Task<BuildResponse> DescribeBuildResultAsync(string target, string projectName, HashSet<string> preExisting = null)
        {
            await EnsureConnectedAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return CollectBuildResult(target, projectName, preExisting);
        }

        /// <summary>Main-thread only. Description text embeds a live timestamp for every message
        /// TwinCAT itself adds (build diagnostics, system/license notices), so it's a reliable dedupe
        /// key even across repeated identical-looking failures.</summary>
        private HashSet<string> SnapshotErrorDescriptions()
        {
            var descriptions = new HashSet<string>();
            ErrorItems errorItems = _dte.ToolWindows.ErrorList.ErrorItems;
            for (int i = 1; i <= errorItems.Count; i++)
            {
                descriptions.Add(errorItems.Item(i).Description);
            }

            return descriptions;
        }

        private BuildResponse CollectBuildResult(string target, string projectName, HashSet<string> preExisting = null)
        {
            var response = new BuildResponse
            {
                Target = target,
                Project = projectName,
                Messages = new List<BuildMessage>()
            };

            ErrorItems errorItems = _dte.ToolWindows.ErrorList.ErrorItems;
            int errors = 0;
            int warnings = 0;
            for (int i = 1; i <= errorItems.Count; i++)
            {
                ErrorItem item = errorItems.Item(i);
                if (preExisting != null && preExisting.Contains(item.Description))
                {
                    continue;
                }

                bool isWarning = item.ErrorLevel == vsBuildErrorLevel.vsBuildErrorLevelMedium;
                if (isWarning)
                {
                    warnings++;
                }
                else
                {
                    errors++;
                }

                response.Messages.Add(new BuildMessage
                {
                    Severity = isWarning ? "warning" : "error",
                    Description = item.Description,
                    File = item.FileName,
                    Line = item.Line
                });
            }

            response.Errors = errors;
            response.Warnings = warnings;
            return response;
        }
    }
}
