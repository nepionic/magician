using System.Collections.Generic;

namespace Nepionic_Magician.Dtos
{
    public sealed class DebuggerStatusResponse
    {
        public string CurrentMode { get; set; }
        public string LastBreakReason { get; set; }
        public string CurrentProcessName { get; set; }
        public string CurrentProgramName { get; set; }
        public int BreakpointCount { get; set; }
        public bool HasCurrentStackFrame { get; set; }
    }

    public sealed class OutputPaneListResponse
    {
        public List<string> Names { get; set; } = new List<string>();
    }

    public sealed class OutputPaneTextResponse
    {
        public string Name { get; set; }
        public string Text { get; set; }
    }

    public sealed class CdsCommandResponse
    {
        public string Command { get; set; }
        public string Guid { get; set; }
    }

    public sealed class CdsCommandEntry
    {
        public string Name { get; set; }
        public string Guid { get; set; }
    }

    public sealed class CdsCommandListResponse
    {
        public List<CdsCommandEntry> Commands { get; set; } = new List<CdsCommandEntry>();
    }

    public sealed class DteCommandEntry
    {
        public string Name { get; set; }
        public string LocalizedName { get; set; }
        public int Id { get; set; }
    }

    public sealed class DteCommandListResponse
    {
        public List<DteCommandEntry> Commands { get; set; } = new List<DteCommandEntry>();
    }

    public sealed class AssemblyInfoResponse
    {
        public string TypeFullName { get; set; }
        public string AssemblyFullName { get; set; }
        public string AssemblyLocation { get; set; }
    }

    public sealed class OpenDocumentDiagnosticResponse
    {
        public string DocumentFullName { get; set; }
        public string DocumentKind { get; set; }
        public string DocumentType { get; set; }
        public string DocumentLanguage { get; set; }
        public string WindowCaption { get; set; }
        public string WindowType { get; set; }
        public string WindowObjectTypeName { get; set; }
        public string DocumentObjectTypeName { get; set; }
        public bool? IsTextDocument { get; set; }
        public int? TextDocumentLineCount { get; set; }
    }
}
