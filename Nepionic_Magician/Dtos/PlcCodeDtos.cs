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

    public sealed class CreateGvlRequest
    {
        public string Name { get; set; }
        public string Declaration { get; set; }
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
