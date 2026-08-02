using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using EnvDTE;
using EnvDTE80;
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

        public async Task<ActivateConfigurationResponse> ActivateConfigurationAsync(bool force)
        {
            ITcSysManager3 sysManager = await GetSysManagerAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                sysManager.ActivateConfiguration();
            }
            catch (System.Exception ex)
            {
                throw new ApiException("Activation failed: " + ex.Message, "ACTIVATION_FAILED");
            }

            bool restarted = false;
            if (force)
            {
                try
                {
                    sysManager.StartRestartTwinCAT();
                    restarted = true;
                }
                catch (System.Exception ex)
                {
                    throw new ApiException("Configuration activated but restart into Run failed: " + ex.Message, "RESTART_FAILED");
                }
            }

            return new ActivateConfigurationResponse
            {
                Activated = true,
                Restarted = restarted,
                Message = restarted
                    ? "Configuration activated and TwinCAT restarted into Run."
                    : "Configuration activated. Call with force=true to also restart into Run."
            };
        }

        private static readonly HashSet<string> ValidBuildTargets =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "build", "rebuild", "clean" };

        /// <summary>
        /// Build/rebuild/clean the whole solution (the VS/TcXaeShell project - I/O config, PLC
        /// projects, everything). Per-PLC-project builds do NOT go through here - EnvDTE.SolutionBuild
        /// operates at VS-project granularity, and a TwinCAT solution normally has exactly one VS
        /// project (the .tsproj) with multiple PLC projects nested inside it as tree children, so
        /// SolutionBuild.BuildProject can't distinguish between them. Single-PLC-project builds use
        /// ITcPlcProject.CompileProject() instead - see TcPlcService.BuildAsync.
        /// EnvDTE.SolutionBuild only exposes Clean/Build at solution scope (confirmed via reflection
        /// over EnvDTE.dll - no Rebuild member exists), so "rebuild" here is Clean(true) then Build(true).
        /// </summary>
        public async Task<BuildResponse> BuildAsync(BuildRequest request)
        {
            await EnsureConnectedAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_dte?.Solution == null)
            {
                throw new ApiException("No solution loaded.", "NO_PROJECT");
            }

            string target = string.IsNullOrWhiteSpace(request.Target) ? "build" : request.Target.ToLowerInvariant();
            if (!ValidBuildTargets.Contains(target))
            {
                throw new ApiException(
                    $"Invalid target '{request.Target}'. Must be one of: build, rebuild, clean.",
                    "INVALID_BUILD_TARGET");
            }

            // Snapshot the Error List *before* building - it also accumulates unrelated,
            // non-build entries (e.g. TwinCAT system/license messages from a prior activation) that
            // EnvDTE gives us no way to clear, and those would otherwise be misreported as failures
            // of this build forever after. Only entries that weren't already present go into the result.
            HashSet<string> preExisting = SnapshotErrorDescriptions();

            SolutionBuild solutionBuild = _dte.Solution.SolutionBuild;
            switch (target)
            {
                case "clean":
                    solutionBuild.Clean(true);
                    break;
                case "rebuild":
                    solutionBuild.Clean(true);
                    solutionBuild.Build(true);
                    break;
                default:
                    solutionBuild.Build(true); // synchronous; blocks the UI thread for the build duration, same as a manual Build
                    break;
            }

            return CollectBuildResult(target, null, preExisting);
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
        /// Raw VS-project-level diagnostic (a rung above the typed /solution/projects/plc collection) -
        /// lists every project in the solution and, for COM-backed ones, which TCatSysManagerLib
        /// interfaces its .Object actually implements. Same "discover the real shape empirically
        /// instead of guessing" role as GET /solution/tree, one level up the resource hierarchy.
        /// </summary>
        public async Task<List<SolutionProjectInfo>> GetSolutionProjectsAsync()
        {
            DTE2 dte = await GetDteAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            var result = new List<SolutionProjectInfo>();
            Projects projects = dte.Solution?.Projects;
            if (projects == null)
            {
                return result;
            }

            for (int i = 1; i <= projects.Count; i++)
            {
                Project project = projects.Item(i);
                object obj = SafeGet(() => project.Object);
                result.Add(new SolutionProjectInfo
                {
                    Name = SafeGet(() => project.Name),
                    UniqueName = SafeGet(() => project.UniqueName),
                    Kind = SafeGet(() => project.Kind),
                    ObjectTypeName = DescribeProjectObject(obj)
                });
            }

            return result;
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
        /// something (e.g. ITcPlcProject.CompileProject()) and then pass this snapshot to
        /// DescribeBuildResultAsync to report only what's new. Must be called before the build starts.
        /// </summary>
        public async Task<HashSet<string>> CaptureErrorSnapshotAsync()
        {
            await EnsureConnectedAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            return SnapshotErrorDescriptions();
        }

        /// <summary>
        /// Reads the current Error List into a BuildResponse without triggering a build - used by
        /// TcPlcService.BuildAsync after calling ITcPlcProject.CompileProject() directly, so both
        /// solution-level and PLC-project-level builds report errors/warnings identically.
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
