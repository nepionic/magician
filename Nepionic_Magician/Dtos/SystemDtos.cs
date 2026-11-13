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
        public bool Force { get; set; }

        /// <summary>
        /// Optional VS project name of the TwinCAT project (.tsproj) to activate - only needed when the
        /// solution holds more than one. Omitted = the first TwinCAT project found (previous behaviour).
        /// </summary>
        public string Project { get; set; }
    }

    public sealed class ActivateConfigurationResponse
    {
        public bool Activated { get; set; }
        public bool Restarted { get; set; }
        public string Message { get; set; }
    }

    public sealed class BuildRequest
    {
        /// <summary>"build" (default), "rebuild", or "clean".</summary>
        public string Target { get; set; }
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
        public string Project { get; set; }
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

    public sealed class SolutionProjectInfo
    {
        public string Name { get; set; }
        public string UniqueName { get; set; }
        public string Kind { get; set; }
        public string ObjectTypeName { get; set; }
    }

    public sealed class SolutionProjectListResponse
    {
        public List<SolutionProjectInfo> Projects { get; set; } = new List<SolutionProjectInfo>();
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
