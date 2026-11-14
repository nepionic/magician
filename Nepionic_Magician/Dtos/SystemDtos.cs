using System.Collections.Generic;

namespace Nepionic_Magician.Dtos
{
    public sealed class SystemStatusResponse
    {
        public bool SolutionLoaded { get; set; }
        public string SolutionPath { get; set; }
        public bool TcProjectFound { get; set; }
        public string AmsNetId { get; set; }
        public string IdeVersion { get; set; }
    }

    public sealed class SystemStateResponse
    {
        public string State { get; set; }
        public string AdsState { get; set; }
    }

    public sealed class SetSystemStateRequest
    {
        public string State { get; set; }
    }

    public sealed class SetSystemStateResponse
    {
        public string RequestedState { get; set; }
        public string CurrentState { get; set; }
        public string AmsNetId { get; set; }
    }

    public sealed class TreeNode
    {
        public string Name { get; set; }
        public string PathName { get; set; }
        public int ItemType { get; set; }
        public string ItemSubTypeName { get; set; }
        public List<TreeNode> Children { get; set; } = new List<TreeNode>();
    }

    public sealed class CreateSolutionRequest
    {
        public string Name { get; set; }
        public string Path { get; set; }
    }

    public sealed class CreateSolutionResponse
    {
        public string Solution { get; set; }
        public string Project { get; set; }
        public string PlcProject { get; set; }
        public string PlcProjectSubTypeName { get; set; }
    }

    public sealed class SetTargetRequest
    {
        public string AmsNetId { get; set; }
    }

    public sealed class SetTargetResponse
    {
        public string AmsNetId { get; set; }
    }

    public sealed class ActivateConfigurationRequest
    {
        /// <summary>Restart TwinCAT into Run after activating (the new configuration only takes effect then). Default false.</summary>
        public bool? Restart { get; set; }

        /// <summary>Older name for Restart, still accepted.</summary>
        public bool Force { get; set; }

        /// <summary>
        /// Optional TwinCAT project (.tsproj) to activate: project GUID, unique name, or a name matching
        /// exactly one project (same resolution as /solution/projects/{id}/build). Omitted = the first
        /// TwinCAT project in the solution.
        /// </summary>
        public string Project { get; set; }

        /// <summary>How long to wait for the target to report Run after a restart. Default 60.</summary>
        public int? TimeoutSeconds { get; set; }
    }

    public sealed class ActivateConfigurationResponse
    {
        public bool Activated { get; set; }
        public bool Restarted { get; set; }

        /// <summary>Unique name of the TwinCAT project whose configuration was activated.</summary>
        public string Project { get; set; }

        public string TargetNetId { get; set; }

        /// <summary>Target system state (ADS port 10000) when the call returned - after a restart, the state it reached within the timeout.</summary>
        public string SystemState { get; set; }

        public string Message { get; set; }
    }

    public sealed class VersionResponse
    {
        public string Name { get; set; }

        /// <summary>VSIX manifest version (source.extension.vsixmanifest Identity Version).</summary>
        public string ExtensionVersion { get; set; }
        public string AssemblyVersion { get; set; }

        /// <summary>Git commit the build was made from (12 chars), its branch, and whether the working tree had uncommitted changes at build time.</summary>
        public string GitCommit { get; set; }
        public string GitBranch { get; set; }
        public bool? GitDirty { get; set; }
        public string BuildTimeUtc { get; set; }
        public string BuildConfiguration { get; set; }
        public string AssemblyPath { get; set; }

        /// <summary>The IDE hosting the extension: "TcXaeShell" or "devenv" (Visual Studio).</summary>
        public string HostProcess { get; set; }
        public string HostPath { get; set; }
        public string HostVersion { get; set; }

        /// <summary>True when running in Visual Studio's Experimental instance (devenv /rootsuffix Exp).</summary>
        public bool ExperimentalInstance { get; set; }

        /// <summary>TwinCAT PLC build loaded in this process (e.g. "Build_4026.25"), once a TwinCAT solution has loaded it.</summary>
        public string TwinCatPlcBuild { get; set; }
        public int Port { get; set; }
        public string ApiPrefix { get; set; }
    }

    public sealed class CloseIdeRequest
    {
        /// <summary>Save All before closing (default true). If false and anything is unsaved, the close is refused.</summary>
        public bool SaveAll { get; set; } = true;
    }

    public sealed class CloseIdeResponse
    {
        public bool Closing { get; set; }
        public int ProcessId { get; set; }
        public string Message { get; set; }
    }

    public sealed class BuildRequest
    {
        /// <summary>"build" (default), "rebuild", or "clean".</summary>
        public string Target { get; set; }

        /// <summary>How long to wait for VS's build manager to report completion. Default 600.</summary>
        public int? TimeoutSeconds { get; set; }
    }

    public sealed class BuildProjectResult
    {
        public string Name { get; set; }
        public string UniqueName { get; set; }
        public string ProjectGuid { get; set; }
        public bool Succeeded { get; set; }
    }

    public sealed class BuildMessage
    {
        public string Severity { get; set; }
        public string Description { get; set; }
        public string File { get; set; }
        public int Line { get; set; }
    }

    public sealed class BuildResponse
    {
        public string Target { get; set; }

        /// <summary>Unique name of the project built; null for a solution build.</summary>
        public string Project { get; set; }

        public string ProjectGuid { get; set; }

        /// <summary>VS build manager's own verdict (IVsUpdateSolutionEvents.UpdateSolution_Done fSucceeded, and not cancelled).</summary>
        public bool Succeeded { get; set; }

        public bool Cancelled { get; set; }

        /// <summary>Per-project results from IVsUpdateSolutionEvents2.UpdateProjectCfg_Done, in completion order.</summary>
        public List<BuildProjectResult> Projects { get; set; } = new List<BuildProjectResult>();

        /// <summary>The "========== ..." lines from the Build pane, e.g. "========== Build: 1 succeeded or up-to-date, 0 failed, 0 skipped ==========".</summary>
        public List<string> SummaryLines { get; set; } = new List<string>();

        /// <summary>Full Build output pane text after the build (VS clears the pane when a build starts).</summary>
        public string BuildPaneText { get; set; }

        /// <summary>From the Error List - known to miss some errors (see skill Critical Rule 20); check BuildPaneText too.</summary>
        public int Errors { get; set; }
        public int Warnings { get; set; }
        public List<BuildMessage> Messages { get; set; } = new List<BuildMessage>();
    }

    public sealed class PlcProjectListResponse
    {
        public List<string> Names { get; set; } = new List<string>();
    }

    public sealed class CreateLibraryProjectRequest
    {
        public string Name { get; set; }

        /// <summary>Name of the PLC project itself, if it should differ from the VS project name (Name).</summary>
        public string PlcName { get; set; }
    }

    public sealed class CreateLibraryProjectResponse
    {
        public string Project { get; set; }
        public string PlcName { get; set; }
        public string PlcProject { get; set; }
        public string PlcProjectSubTypeName { get; set; }
    }

    public sealed class HierarchyProjectInfo
    {
        public string Name { get; set; }

        /// <summary>"tsproj" (TwinCAT project), "tspproj" (standalone PLC project), "plcproj" (PLC project), or the file extension otherwise - from ProjectFile.</summary>
        public string Kind { get; set; }

        /// <summary>IVsSolution unique name - what SolutionBuild/IVsSolution use to identify the project.</summary>
        public string UniqueName { get; set; }

        /// <summary>Project file on disk (IVsProject.GetMkDocument of the root item), if the hierarchy is an IVsProject.</summary>
        public string ProjectFile { get; set; }

        /// <summary>VSHPROPID_TypeGuid - the project type.</summary>
        public string TypeGuid { get; set; }

        /// <summary>VSHPROPID_ProjectIDGuid - this project's own GUID (for TwinCAT: the .sln entry GUID for a .tsproj/.tspproj, the .xti/.plcproj ProjectGuid for a PLC project - to be confirmed live).</summary>
        public string ProjectGuid { get; set; }

        /// <summary>The parent project's VSHPROPID_ProjectIDGuid; null when the parent is the solution.</summary>
        public string ParentGuid { get; set; }

        /// <summary>Name of the hierarchy this one is nested under (VSHPROPID_ParentHierarchy). Ambiguous on its own - the solution and a project can share a name - so use ParentUniqueName/ParentIsSolution to identify the parent.</summary>
        public string ParentName { get; set; }

        /// <summary>Parent's IVsSolution unique name if the parent is a project; the .sln path if the parent is the solution itself.</summary>
        public string ParentUniqueName { get; set; }

        /// <summary>True if this project sits directly under the solution (its parent hierarchy is the solution).</summary>
        public bool ParentIsSolution { get; set; }

        /// <summary>Display name of the project's active configuration per the solution build manager, e.g. "Release|TwinCAT OS (x64)".</summary>
        public string ActiveConfiguration { get; set; }

        /// <summary>True if the active configuration exposes an IVsBuildableProjectCfg - i.e. VS's build manager can build/rebuild/clean it as its own project.</summary>
        public bool Buildable { get; set; }

        /// <summary>COM interfaces the automation object (VSHPROPID_ExtObject -> EnvDTE.Project.Object) implements, same format as /solution/projects.</summary>
        public string ObjectTypeName { get; set; }
    }

    public sealed class HierarchyProjectListResponse
    {
        public int Count { get; set; }
        public List<HierarchyProjectInfo> Projects { get; set; } = new List<HierarchyProjectInfo>();
    }

    public sealed class RenameTreeItemRequest
    {
        public string Name { get; set; }
    }

    public sealed class RenameTreeItemResponse
    {
        public string PathName { get; set; }
        public string OldName { get; set; }
        public string NewName { get; set; }
    }

    public sealed class MoveTreeItemRequest
    {
        /// <summary>PathName of the destination parent (the item to move *into*), not the new sibling path.</summary>
        public string DestPath { get; set; }
    }

    public sealed class MoveTreeItemResponse
    {
        public string OldPathName { get; set; }
        public string NewPathName { get; set; }
    }
}
