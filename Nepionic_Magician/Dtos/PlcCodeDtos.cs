using System.Collections.Generic;

namespace Nepionic_Magician.Dtos
{
    public sealed class CreatePouRequest
    {
        public string Name { get; set; }
        public string Type { get; set; }
        public string ReturnType { get; set; } = "BOOL";
        public string Declaration { get; set; }
        public string Implementation { get; set; }

        /// <summary>Location relative to the PLC project root, '/'-delimited (e.g. "Programs/Sub").
        /// Auto-created if missing. Omitted/empty defaults to "POUs".</summary>
        public string FolderPath { get; set; }
    }

    public sealed class CreatePouResponse
    {
        public string Name { get; set; }
        public string Type { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
        public bool LinkedToTask { get; set; }
    }

    public sealed class PouCodeResponse
    {
        public string Path { get; set; }
        public string Declaration { get; set; }
        public string Implementation { get; set; }
    }

    public sealed class SetPouCodeRequest
    {
        public string Declaration { get; set; }
        public string Implementation { get; set; }
    }

    public sealed class SetPouCodeResponse
    {
        public string Path { get; set; }
        public List<string> Updated { get; set; } = new List<string>();

        /// <summary>True once the edit was verified in the item's file on disk; null if the file couldn't be determined.</summary>
        public bool? SavedToDisk { get; set; }
    }

    // --- Methods (TREEITEMTYPE_PLCMETHOD, subtype 609) - children of a FunctionBlock POU ---

    public sealed class CreateMethodRequest
    {
        public string Name { get; set; }
        public string ReturnType { get; set; }
        public string Declaration { get; set; }
        public string Implementation { get; set; }
    }

    public sealed class CreateMethodResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
    }

    // --- Properties (TREEITEMTYPE_PLCPROP, subtype 611) - children of a FunctionBlock POU,
    // themselves containing Get/Set accessor children. Diagnostic child-listing on the response is
    // deliberate while this is still being empirically verified. ---

    public sealed class CreatePropertyRequest
    {
        public string Name { get; set; }
        public string Type { get; set; }
    }

    public sealed class CreatePropertyResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
        public List<string> Children { get; set; } = new List<string>();
    }

    /// <summary>Get/Set accessors don't auto-create under a new Property (confirmed live) - each
    /// needs its own explicit creation call.</summary>
    public sealed class CreatePropertyAccessorResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
    }

    /// <summary>Plain-text source view of a POU (Declaration + Implementation, plus each Method's
    /// own Declaration + Implementation for a FunctionBlock) - a human-readable "single file"
    /// rendering, as opposed to GetProjectRawXmlAsync's TwinCAT XML/CDATA dump.</summary>
    public sealed class PouSourceResponse
    {
        public string Path { get; set; }
        public string Source { get; set; }
    }

    /// <summary>Reverse of PouSourceResponse - a single plain-text "file" that gets parsed back into
    /// the POU's own Declaration/Implementation plus, for a FunctionBlock, each named Method's own
    /// Declaration/Implementation (matched against EXISTING method children - does not create new
    /// ones; create those first via POST .../methods).</summary>
    public sealed class SetPouSourceRequest
    {
        public string Source { get; set; }
    }

    public sealed class SetPouSourceResponse
    {
        public string Path { get; set; }
        public List<string> Updated { get; set; } = new List<string>();

        /// <summary>True once the edit was verified in the item's file on disk; null if the file couldn't be determined.</summary>
        public bool? SavedToDisk { get; set; }
    }

    public sealed class CreateGvlRequest
    {
        public string Name { get; set; }
        public string Declaration { get; set; }

        /// <summary>Location relative to the PLC project root, '/'-delimited. Auto-created if
        /// missing. Omitted/empty defaults to "GVLs".</summary>
        public string FolderPath { get; set; }
    }

    public sealed class CreateGvlResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
    }

    public sealed class GvlCodeResponse
    {
        public string Path { get; set; }
        public string Declaration { get; set; }
    }

    public sealed class SetGvlCodeRequest
    {
        public string Declaration { get; set; }
    }

    public sealed class SetGvlCodeResponse
    {
        public string Path { get; set; }
        public bool Updated { get; set; }

        /// <summary>True once the edit was verified in the item's file on disk; null if the file couldn't be determined.</summary>
        public bool? SavedToDisk { get; set; }
    }

    public sealed class CreateDutRequest
    {
        public string Name { get; set; }
        public string DutType { get; set; }
        public string Declaration { get; set; }

        /// <summary>Required only when DutType is "Alias" - the underlying type being aliased (e.g.
        /// "INT"). Confirmed live: CreateChild throws "Base class not specified!" for Alias without
        /// this passed as vInfo, unlike Struct/Enum/Union which just need null.</summary>
        public string BaseType { get; set; }

        /// <summary>Location relative to the PLC project root, '/'-delimited. Auto-created if
        /// missing. Omitted/empty defaults to "DUTs".</summary>
        public string FolderPath { get; set; }
    }

    public sealed class CreateDutResponse
    {
        public string Name { get; set; }
        public string DutType { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
    }

    public sealed class DutCodeResponse
    {
        public string Path { get; set; }
        public string Declaration { get; set; }
    }

    public sealed class SetDutCodeRequest
    {
        public string Declaration { get; set; }
    }

    public sealed class SetDutCodeResponse
    {
        public string Path { get; set; }
        public bool Updated { get; set; }

        /// <summary>True once the edit was verified in the item's file on disk; null if the file couldn't be determined.</summary>
        public bool? SavedToDisk { get; set; }
    }

    // --- Folders (TREEITEMTYPE_PLCFOLDER, subtype 601) ---

    public sealed class CreateFolderRequest
    {
        public string Name { get; set; }

        /// <summary>Parent location relative to the PLC project root, '/'-delimited. Auto-created
        /// if missing. Omitted/empty means create directly at the project root.</summary>
        public string FolderPath { get; set; }
    }

    public sealed class CreateFolderResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
    }

    // --- Interfaces (TREEITEMTYPE_PLCITF, subtype 618) - container-level only, mirrors DUTs/GVLs ---

    public sealed class CreateInterfaceRequest
    {
        public string Name { get; set; }
        public string Declaration { get; set; }

        /// <summary>Location relative to the PLC project root, '/'-delimited. Auto-created if
        /// missing. Omitted/empty means the PLC project root (no Beckhoff-standard "Interfaces"
        /// folder convention exists to default to).</summary>
        public string FolderPath { get; set; }
    }

    public sealed class CreateInterfaceResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
    }

    public sealed class InterfaceCodeResponse
    {
        public string Path { get; set; }
        public string Declaration { get; set; }
    }

    public sealed class SetInterfaceCodeRequest
    {
        public string Declaration { get; set; }
    }

    public sealed class SetInterfaceCodeResponse
    {
        public string Path { get; set; }
        public bool Updated { get; set; }

        /// <summary>True once the edit was verified in the item's file on disk; null if the file couldn't be determined.</summary>
        public bool? SavedToDisk { get; set; }
    }

    // --- Task program linking (TREEITEMTYPE_PLCPROGREF, subtype 650) - links an existing Program
    // POU into an existing Task's call list. Does NOT create Task entities themselves. ---

    public sealed class LinkProgramToTaskRequest
    {
        public string ProgramName { get; set; }
    }

    public sealed class LinkProgramToTaskResponse
    {
        public string TaskName { get; set; }
        public string ProgramName { get; set; }
        public string Path { get; set; }
        public bool AlreadyLinked { get; set; }
    }

    public sealed class UnlinkProgramFromTaskResponse
    {
        public string TaskName { get; set; }
        public string ProgramName { get; set; }
        public bool Removed { get; set; }
    }

    public sealed class TaskProgramListResponse
    {
        public string TaskName { get; set; }
        public List<string> Programs { get; set; } = new List<string>();
    }

    // --- Project metadata (Company/Title/Version/Author/etc - the "Project Information"
    // properties, stored in the .plcproj file's PropertyGroup) ---

    public sealed class PlcProjectMetadataResponse
    {
        public string Company { get; set; }
        public string Title { get; set; }
        public string Version { get; set; }
        public bool? Released { get; set; }
        public string DefaultNamespace { get; set; }
        public string Placeholder { get; set; }
        public string Author { get; set; }
        public bool? ReferencedLibrary { get; set; }
    }

    public sealed class SetPlcProjectMetadataRequest
    {
        public string Company { get; set; }
        public string Title { get; set; }
        public string Version { get; set; }
        public bool? Released { get; set; }
        public string DefaultNamespace { get; set; }
        public string Placeholder { get; set; }
        public string Author { get; set; }
        public bool? ReferencedLibrary { get; set; }
    }

    public sealed class SetPlcProjectMetadataResponse
    {
        public PlcProjectMetadataResponse Metadata { get; set; }
        public List<string> Updated { get; set; } = new List<string>();
    }

    // --- Library references (ITcPlcLibraryManager.AddLibrary - matches a referenced project's
    // Placeholder/Version/Company from PUT .../metadata) ---

    public sealed class AddLibraryReferenceRequest
    {
        /// <summary>The target library's Placeholder value (not necessarily its PLC project name).</summary>
        public string Name { get; set; }
        public string Version { get; set; }
        public string Company { get; set; }
    }

    public sealed class AddLibraryReferenceResponse
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string Company { get; set; }
    }

    // --- Tasks - TwinCAT has TWO distinct kinds, confirmed live via a hand-created reference pair
    // (2026-08-03):
    //   1. The REAL real-time task (TREEITEMTYPE_TASK=1) lives under the solution-level TIRT root
    //      (System > Real-Time > Tasks) - THIS is what actually owns Priority/CycleTime for
    //      scheduling purposes. CycleTime here is in 100ns TICKS, not microseconds (confirmed:
    //      "47.000 ms" in the IDE's Cycle Ticks field round-tripped as raw CycleTime=470000).
    //   2. The PLC-side "referenced task" (TREEITEMTYPE_PLCTASK=621, what CreateTaskAsync below
    //      creates) is just a named pointer - its own Priority/CycleTime are cosmetic/unused; the
    //      thing that actually matters is a <PlcTaskDef><LinkedTask>TIRT^<name></LinkedTask></PlcTaskDef>
    //      element (confirmed via raw ProduceXml on a real working task) pointing at #1. A
    //      referenced task with NO assignment (or an invalid one) downloads and logs in without any
    //      error, but never actually cycles - this was the real root cause of an extended, costly
    //      debugging session before being found. ---

    public sealed class CreateRealTimeTaskRequest
    {
        public string Name { get; set; }

        /// <summary>Raw cycle ticks, 1-65535 - directly maps to the underlying CycleTime property.
        /// NOT a time value: the actual execution period is ticks x the system's separately-configured
        /// base time, which this API has no visibility into, so it isn't computed or reported here.
        /// Defaults to 1000 if omitted.</summary>
        public uint? CycleTicks { get; set; }

        /// <summary>Defaults to 20 if omitted.</summary>
        public uint? Priority { get; set; }
    }

    public sealed class CreateRealTimeTaskResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public uint CycleTicks { get; set; }
        public uint Priority { get; set; }
    }

    public sealed class RealTimeTaskListResponse
    {
        public List<string> Names { get; set; } = new List<string>();
    }

    public sealed class RealTimeTaskResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public uint CycleTicks { get; set; }
        public uint Priority { get; set; }
    }

    public sealed class UpdateRealTimeTaskRequest
    {
        public uint? CycleTicks { get; set; }
        public uint? Priority { get; set; }
    }

    public sealed class DeleteRealTimeTaskResponse
    {
        public string Name { get; set; }
        public bool Deleted { get; set; }
    }

    public sealed class CreateTaskRequest
    {
        public string Name { get; set; }

        /// <summary>Name of the real-time task (under TIRT) to bind this reference to at creation
        /// time - required. Confirmed live: CreateChild's own name validation requires this
        /// reference's item name to match an existing real-time task's name at creation ("No task 'X'
        /// found in Realtime-Settings!" - vInfo does NOT decouple this despite looking like the usual
        /// template-name-as-vInfo pattern elsewhere in this file). To still support a distinct
        /// reference name, this method creates with realTimeTaskName as the item's own name first
        /// (which auto-populates LinkedTask correctly), then renames to the requested Name - renaming
        /// was confirmed live to preserve the LinkedTask assignment.</summary>
        public string RealTimeTaskName { get; set; }

        public string FolderPath { get; set; }
    }

    public sealed class CreateTaskResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string SubTypeName { get; set; }
        public string LinkedTask { get; set; }
    }

    public sealed class TaskListResponse
    {
        public List<string> Names { get; set; } = new List<string>();
    }

    public sealed class TaskResponse
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string LinkedTask { get; set; }
    }

    /// <summary>"Assign to Task" - links a PLC-side referenced task (TREEITEMTYPE_PLCTASK) to a
    /// real-time task under TIRT by name (server prefixes with "TIRT^"). Re-assignable at any time to
    /// point a referenced task at a different real-time task. Uses the real typed COM property,
    /// ITcPlcTaskReference.LinkedTask (string get/set) - not XML manipulation.</summary>
    public sealed class AssignTaskRequest
    {
        public string RealTimeTaskName { get; set; }
    }

    public sealed class AssignTaskResponse
    {
        public string TaskName { get; set; }
        public string LinkedTask { get; set; }
    }

    // --- Generic rename/move/delete for any named child under a PLC project (folders, POUs, tasks,
    // etc) - resolved via the same LookupChild-based path walk as every other PLC-scoped endpoint
    // here, unlike /solution/tree/rename|move which resolve via ITcSysManager3.LookupTreeItem and
    // cannot reach hidden subitems like the "<name> Project" node itself or anything under it. ---

    public sealed class DeletePlcItemResponse
    {
        public string Name { get; set; }
        public bool Deleted { get; set; }
    }
}
