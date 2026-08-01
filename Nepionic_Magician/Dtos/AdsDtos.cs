using System.Collections.Generic;

namespace Nepionic_Magician.Dtos
{
    public sealed class AdsConnectRequest
    {
        public string AmsNetId { get; set; }
        public int Port { get; set; } = 851;
    }

    public sealed class AdsConnectResponse
    {
        public string AmsNetId { get; set; }
        public int Port { get; set; }
        public string State { get; set; }
    }

    public sealed class AdsConnectionStatusResponse
    {
        public bool Connected { get; set; }
        public string AmsNetId { get; set; }
        public int? Port { get; set; }
    }

    public sealed class DisconnectResponse
    {
        public bool Connected { get; set; }
    }

    public sealed class SymbolInfo
    {
        public string Path { get; set; }
        public string Type { get; set; }
        public int Size { get; set; }
        public string Comment { get; set; }
    }

    public sealed class SymbolListResponse
    {
        public List<SymbolInfo> Symbols { get; set; } = new List<SymbolInfo>();
    }

    public sealed class ReadVariableResponse
    {
        public string Path { get; set; }
        public object Value { get; set; }
        public string Type { get; set; }
    }

    public sealed class WriteVariableRequest
    {
        public string Path { get; set; }
        public object Value { get; set; }
    }

    public sealed class WriteVariableResponse
    {
        public string Path { get; set; }
        public bool Written { get; set; }
        public string Type { get; set; }
    }
}
