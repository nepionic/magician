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
}
