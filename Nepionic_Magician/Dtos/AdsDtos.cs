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

        /// <summary>PLC attributes on the symbol, e.g. "monitoring=call" on a property.</summary>
        public List<string> Attributes { get; set; } = new List<string>();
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
    public sealed class RpcInvokeRequest
    {
        /// <summary>Instance path of the FB/program, e.g. "AlphaProgram.magic_dildo".</summary>
        public string Path { get; set; }
        public string Method { get; set; }

        /// <summary>Input arguments: an object keyed by parameter name, or an array in declaration order.</summary>
        public object Args { get; set; }
    }

    public sealed class RpcParameterInfo
    {
        public string Name { get; set; }
        public string Type { get; set; }

        /// <summary>"in", "out", or "inout".</summary>
        public string Direction { get; set; }
    }

    public sealed class RpcMethodInfo
    {
        public string Name { get; set; }
        public string ReturnType { get; set; }
        public bool IsVoid { get; set; }
        public List<RpcParameterInfo> Parameters { get; set; } = new List<RpcParameterInfo>();
    }

    public sealed class RpcMethodListResponse
    {
        public string Path { get; set; }
        public List<RpcMethodInfo> Methods { get; set; } = new List<RpcMethodInfo>();
    }

    public sealed class RpcInvokeResponse
    {
        public string Path { get; set; }
        public string Method { get; set; }
        public RpcMethodInfo Signature { get; set; }
        public object ReturnValue { get; set; }

        /// <summary>VAR_OUTPUT values by parameter name.</summary>
        public Dictionary<string, object> Outputs { get; set; } = new Dictionary<string, object>();

        /// <summary>"rpc" normally; "symbolRead:&lt;path&gt;" when a __get&lt;Prop&gt; call was served by reading the property symbol.</summary>
        public string Via { get; set; } = "rpc";
    }
}
