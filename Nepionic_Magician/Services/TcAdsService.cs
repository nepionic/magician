using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using TwinCAT.Ads;
using TwinCAT.Ads.TypeSystem;
using TwinCAT.TypeSystem;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// Owns the persistent ADS client used by /ads/* routes (symbols/variable read-write). This is
    /// a managed TCP client, not a COM object, so its calls do NOT need to hop to the VS UI thread -
    /// only auto-detecting the AmsNetId (via TcSysManagerService.GetTargetNetIdAsync) does.
    ///
    /// System state (Config/Run, ADS port 10000) is handled here too, but via short-lived,
    /// independent connections - it does not require /ads/connect to have been called first.
    /// </summary>
    internal sealed class TcAdsService
    {
        private AdsClient _client;
        private string _connectedAmsNetId;
        private int _connectedPort;

        public async Task<AdsConnectResponse> ConnectAsync(AdsConnectRequest request, TcSysManagerService sysManager)
        {
            string amsNetId = request.AmsNetId;
            if (string.IsNullOrWhiteSpace(amsNetId))
            {
                try
                {
                    amsNetId = await sysManager.GetTargetNetIdAsync();
                }
                catch (ApiException)
                {
                    throw new ApiException(
                        "AmsNetId not specified and could not be auto-detected. Open a TwinCAT project or specify amsNetId.",
                        "AMS_NETID_REQUIRED");
                }
            }

            int port = request.Port > 0 ? request.Port : 851;

            try
            {
                _client?.Dispose();

                var client = new AdsClient();
                client.Connect(amsNetId, port);

                StateInfo state = client.ReadState();

                _client = client;
                _connectedAmsNetId = amsNetId;
                _connectedPort = port;

                return new AdsConnectResponse
                {
                    AmsNetId = amsNetId,
                    Port = port,
                    State = state.AdsState.ToString()
                };
            }
            catch (Exception ex)
            {
                throw new ApiException("ADS connection failed: " + ex.Message, "ADS_CONNECT_FAILED");
            }
        }

        /// <summary>Non-throwing connection status check - unlike EnsureConnected(), safe to call
        /// whether or not a connection currently exists.</summary>
        public AdsConnectionStatusResponse GetConnectionStatus()
        {
            bool connected = _client != null && _client.IsConnected;
            return new AdsConnectionStatusResponse
            {
                Connected = connected,
                AmsNetId = connected ? _connectedAmsNetId : null,
                Port = connected ? _connectedPort : (int?)null
            };
        }

        public Task<DisconnectResponse> DisconnectAsync()
        {
            _client?.Dispose();
            _client = null;
            _connectedAmsNetId = null;
            _connectedPort = 0;
            return Task.FromResult(new DisconnectResponse { Connected = false });
        }

        private AdsClient EnsureConnected()
        {
            if (_client == null || !_client.IsConnected)
            {
                throw new ApiException("Not connected to an ADS target. Call POST /ads/connection first.", "NOT_CONNECTED");
            }

            return _client;
        }

        public async Task<SymbolListResponse> GetSymbolsAsync(string filter)
        {
            AdsClient client = EnsureConnected();
            var response = new SymbolListResponse();

            System.Text.RegularExpressions.Regex regex = string.IsNullOrWhiteSpace(filter)
                ? null
                : TcAdsSymbolHelper.WildcardToRegex(filter);

            ISymbolCollection<ISymbol> symbols = await TcAdsSymbolHelper.GetSymbolsOrThrowAsync(client);

            foreach (DynamicSymbol symbol in symbols)
            {
                CollectSymbols(symbol, regex, response.Symbols, 0);
            }

            return response;
        }

        /// <summary>
        /// The top-level Symbols collection only holds root instances (program/GVL names) - real
        /// leaf variables live under DynamicSymbol.SubSymbols for any container (struct/FB/program)
        /// type. Recurses into containers and only emits leaves, so /ads/symbols returns actually
        /// readable/writable variable paths instead of just the top-level instance names.
        /// </summary>
        private static void CollectSymbols(DynamicSymbol symbol, System.Text.RegularExpressions.Regex regex, System.Collections.Generic.List<SymbolInfo> results, int depth)
        {
            if (depth > 12 || symbol.IsPointer || symbol.IsReference)
            {
                return;
            }

            bool hasChildren = symbol.IsContainerType && symbol.SubSymbols != null && symbol.SubSymbols.Count > 0;

            if (!hasChildren)
            {
                if (regex == null || regex.IsMatch(symbol.InstancePath))
                {
                    results.Add(new SymbolInfo
                    {
                        Path = symbol.InstancePath,
                        Type = symbol.TypeName,
                        Size = (int)symbol.Size,
                        Comment = symbol.Comment,
                        Attributes = TcAdsSymbolHelper.DescribeAttributes(symbol)
                    });
                }

                return;
            }

            foreach (DynamicSymbol sub in symbol.SubSymbols)
            {
                CollectSymbols(sub, regex, results, depth + 1);
            }
        }

        public async Task<ReadVariableResponse> ReadVariableAsync(string path)
        {
            AdsClient client = EnsureConnected();

            try
            {
                DynamicSymbol symbol = await TcAdsSymbolHelper.FindSymbolAsync(client, path);
                var result = await symbol.ReadValueAsync(CancellationToken.None);

                return new ReadVariableResponse
                {
                    Path = path,
                    Value = result.Value,
                    Type = symbol.TypeName
                };
            }
            catch (ApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to read variable: " + ex.Message, "ADS_READ_FAILED");
            }
        }

        public async Task<WriteVariableResponse> WriteVariableAsync(WriteVariableRequest request)
        {
            AdsClient client = EnsureConnected();

            try
            {
                DynamicSymbol symbol = await TcAdsSymbolHelper.FindSymbolAsync(client, request.Path);
                if (await IsPropertySymbolAsync(client, request.Path))
                {
                    throw new ApiException(
                        $"'{request.Path}' is a property: TwinCAT ignores ADS writes to it (the setter is not called), and its __set accessor isn't RPC-callable either. Expose a {{attribute 'TcRpcEnable'}} method that sets it and call that via POST /ads/rpc.",
                        "PROPERTY_WRITE_NOT_SUPPORTED");
                }

                object value = ConvertJsonValue(request.Value);
                await symbol.WriteValueAsync(value, CancellationToken.None);

                return new WriteVariableResponse
                {
                    Path = request.Path,
                    Written = true,
                    Type = symbol.TypeName
                };
            }
            catch (ApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to write variable: " + ex.Message, "ADS_WRITE_FAILED");
            }
        }

        /// <summary>
        /// Whether path X.Y is a property: TwinCAT lists a property's accessors on the parent instance
        /// as RPC methods __getY / __setY (seen even without TcRpcEnable). The symbol's own attributes
        /// don't help - 'monitoring' isn't exported in the symbol info (verified live).
        /// </summary>
        private static async Task<bool> IsPropertySymbolAsync(AdsClient client, string path)
        {
            int dot = path.LastIndexOf('.');
            if (dot <= 0)
            {
                return false;
            }

            try
            {
                DynamicSymbol parent = await TcAdsSymbolHelper.FindSymbolAsync(client, path.Substring(0, dot));
                if (!(parent is IRpcCallableInstance callable))
                {
                    return false;
                }

                string leaf = path.Substring(dot + 1);
                foreach (IRpcMethod method in callable.RpcMethods)
                {
                    if (string.Equals(method.Name, "__get" + leaf, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(method.Name, "__set" + leaf, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch (ApiException)
            {
                // parent not found - not a property we can identify
            }

            return false;
        }

        // --- RPC: methods marked {attribute 'TcRpcEnable'} on an FB/program instance ---

        private async Task<KeyValuePair<DynamicSymbol, IRpcCallableInstance>> FindRpcInstanceAsync(AdsClient client, string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ApiException("'path' (instance path, e.g. MAIN.fbInstance) is required.", "PATH_REQUIRED");
            }

            DynamicSymbol symbol = await TcAdsSymbolHelper.FindSymbolAsync(client, path);
            if (!(symbol is IRpcCallableInstance callable))
            {
                throw new ApiException($"'{path}' ({symbol.TypeName}) has no callable methods.", "RPC_NOT_SUPPORTED");
            }

            return new KeyValuePair<DynamicSymbol, IRpcCallableInstance>(symbol, callable);
        }

        private static RpcMethodInfo DescribeRpcMethod(IRpcMethod method)
        {
            var info = new RpcMethodInfo { Name = method.Name, ReturnType = method.ReturnType, IsVoid = method.IsVoid() };
            foreach (IRpcMethodParameter parameter in method.Parameters)
            {
                info.Parameters.Add(new RpcParameterInfo
                {
                    Name = parameter.Name,
                    Type = parameter.TypeName,
                    Direction = parameter.IsInput() && parameter.IsOutput() ? "inout" : parameter.IsOutput() ? "out" : "in"
                });
            }

            return info;
        }

        /// <summary>
        /// Lists the RPC-callable methods of an instance. Only methods with the PLC attribute
        /// {attribute 'TcRpcEnable'} are exposed over ADS.
        /// </summary>
        public async Task<RpcMethodListResponse> ListRpcMethodsAsync(string path)
        {
            AdsClient client = EnsureConnected();
            KeyValuePair<DynamicSymbol, IRpcCallableInstance> instance = await FindRpcInstanceAsync(client, path);

            var response = new RpcMethodListResponse { Path = path };
            foreach (IRpcMethod method in instance.Value.RpcMethods)
            {
                response.Methods.Add(DescribeRpcMethod(method));
            }

            return response;
        }

        /// <summary>
        /// Calls an RPC method (AdsClient symbol-based RPC). Each input argument is converted to the
        /// parameter's declared IEC type first - the marshaller needs the exact .NET type (an INT
        /// argument must be a short, not the int JSON produces). VAR_OUTPUT values come back by name.
        /// </summary>
        public async Task<RpcInvokeResponse> InvokeRpcAsync(RpcInvokeRequest request)
        {
            AdsClient client = EnsureConnected();
            KeyValuePair<DynamicSymbol, IRpcCallableInstance> instance = await FindRpcInstanceAsync(client, request.Path);

            IRpcMethod method = null;
            var available = new List<string>();
            foreach (IRpcMethod candidate in instance.Value.RpcMethods)
            {
                available.Add(candidate.Name);
                if (string.Equals(candidate.Name, request.Method, StringComparison.OrdinalIgnoreCase))
                {
                    method = candidate;
                }
            }

            // TwinCAT lists a property's accessors as RPC methods (__get<Prop> / __set<Prop>), but calling
            // them fails with ADS 1808 even with TcRpcEnable on the property and on its accessors, after a
            // full download (verified live). The getter IS reachable: an ADS read of <path>.<Prop> runs it
            // when the property has {attribute 'monitoring' := 'call'}.
            if (method != null && method.Name.StartsWith("__get", StringComparison.OrdinalIgnoreCase) && method.Name.Length > 5)
            {
                string propertyPath = request.Path + "." + method.Name.Substring(5);
                ReadVariableResponse read = await ReadVariableAsync(propertyPath);
                return new RpcInvokeResponse
                {
                    Path = request.Path,
                    Method = method.Name,
                    Signature = DescribeRpcMethod(method),
                    ReturnValue = read.Value,
                    Via = "symbolRead:" + propertyPath
                };
            }

            if (method != null && method.Name.StartsWith("__set", StringComparison.OrdinalIgnoreCase))
            {
                throw new ApiException(
                    $"Property setter {request.Path}.{method.Name} can't be called over ADS (TwinCAT rejects the RPC call, and ADS writes to the property are ignored). Expose a {{attribute 'TcRpcEnable'}} method that sets it and call that instead.",
                    "PROPERTY_SETTER_NOT_CALLABLE");
            }

            if (method == null)
            {
                throw new ApiException(
                    $"No RPC method '{request.Method}' on '{request.Path}'. Callable: {(available.Count == 0 ? "(none - mark methods with {attribute 'TcRpcEnable'})" : string.Join(", ", available))}.",
                    "RPC_METHOD_NOT_FOUND");
            }

            var inputs = new List<IRpcMethodParameter>();
            foreach (IRpcMethodParameter parameter in method.InParameters)
            {
                inputs.Add(parameter);
            }

            object[] args = BuildRpcArguments(inputs, request.Args);

            object returnValue;
            object[] outValues;
            try
            {
                returnValue = instance.Value.InvokeRpcMethod(method.Name, args, out outValues);
            }
            catch (Exception ex)
            {
                throw new ApiException($"RPC call {request.Path}.{method.Name} failed: {ex.Message}", "RPC_CALL_FAILED");
            }

            var response = new RpcInvokeResponse
            {
                Path = request.Path,
                Method = method.Name,
                Signature = DescribeRpcMethod(method),
                ReturnValue = method.IsVoid() ? null : returnValue
            };

            int index = 0;
            foreach (IRpcMethodParameter parameter in method.OutParameters)
            {
                response.Outputs[parameter.Name] = outValues != null && index < outValues.Length ? outValues[index] : null;
                index++;
            }

            return response;
        }

        private static object[] BuildRpcArguments(List<IRpcMethodParameter> inputs, object rawArgs)
        {
            var values = new object[inputs.Count];
            JsonElement args = rawArgs is JsonElement el ? el : default;
            bool byName = rawArgs is JsonElement && args.ValueKind == JsonValueKind.Object;
            bool byPosition = rawArgs is JsonElement && args.ValueKind == JsonValueKind.Array;

            for (int i = 0; i < inputs.Count; i++)
            {
                IRpcMethodParameter parameter = inputs[i];
                JsonElement value = default;
                bool found = false;

                if (byName)
                {
                    foreach (JsonProperty property in args.EnumerateObject())
                    {
                        if (string.Equals(property.Name, parameter.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            value = property.Value;
                            found = true;
                            break;
                        }
                    }
                }
                else if (byPosition && i < args.GetArrayLength())
                {
                    value = args[i];
                    found = true;
                }

                if (!found)
                {
                    throw new ApiException($"Missing argument '{parameter.Name}' ({parameter.TypeName}).", "RPC_ARGUMENT_MISSING");
                }

                values[i] = ConvertToIecType(parameter, value);
            }

            return values;
        }

        private static object ConvertToIecType(IRpcMethodParameter parameter, JsonElement value)
        {
            string type = (parameter.TypeName ?? "").Trim().ToUpperInvariant();
            try
            {
                if (type.StartsWith("STRING") || type.StartsWith("WSTRING"))
                {
                    return value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
                }

                if (type == "BOOL")
                {
                    return value.ValueKind == JsonValueKind.String ? bool.Parse(value.GetString()) : value.GetBoolean();
                }

                double number = value.ValueKind == JsonValueKind.String
                    ? double.Parse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture)
                    : value.GetDouble();

                switch (type)
                {
                    case "SINT": return checked((sbyte)number);
                    case "USINT":
                    case "BYTE": return checked((byte)number);
                    case "INT": return checked((short)number);
                    case "UINT":
                    case "WORD": return checked((ushort)number);
                    case "DINT": return checked((int)number);
                    case "UDINT":
                    case "DWORD": return checked((uint)number);
                    case "LINT": return checked((long)number);
                    case "ULINT":
                    case "LWORD": return checked((ulong)number);
                    case "REAL": return (float)number;
                    case "LREAL": return number;
                }
            }
            catch (Exception ex) when (!(ex is ApiException))
            {
                throw new ApiException($"Argument '{parameter.Name}' is not a valid {parameter.TypeName}: {ex.Message}", "RPC_ARGUMENT_INVALID");
            }

            throw new ApiException($"Argument '{parameter.Name}': type {parameter.TypeName} isn't supported for RPC calls yet (primitive types and STRING only).", "RPC_ARGUMENT_TYPE_UNSUPPORTED");
        }

        private static object ConvertJsonValue(object value)
        {
            if (!(value is JsonElement el))
            {
                return value;
            }

            switch (el.ValueKind)
            {
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.String:
                    return el.GetString();
                case JsonValueKind.Number:
                    if (el.TryGetInt32(out int i))
                    {
                        return i;
                    }
                    if (el.TryGetInt64(out long l))
                    {
                        return l;
                    }
                    return el.GetDouble();
                case JsonValueKind.Null:
                    return null;
                default:
                    return el.GetRawText();
            }
        }

        // --- System Manager state (Config/Run), ADS port 10000 - independent of the /ads/connect session ---

        public async Task<SystemStateResponse> GetSystemStateAsync(TcSysManagerService sysManager)
        {
            string amsNetId = await sysManager.GetTargetNetIdAsync();

            using (var client = new AdsClient())
            {
                try
                {
                    client.Connect(amsNetId, 10000);
                    StateInfo state = client.ReadState();
                    return new SystemStateResponse
                    {
                        State = state.AdsState.ToString(),
                        AdsState = state.AdsState.ToString()
                    };
                }
                catch (Exception ex)
                {
                    throw new ApiException("Failed to read system state: " + ex.Message, "SYSTEM_STATE_READ_FAILED");
                }
            }
        }

        public async Task<SetSystemStateResponse> SetSystemStateAsync(SetSystemStateRequest request, TcSysManagerService sysManager)
        {
            if (!string.Equals(request.State, "Run", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(request.State, "Config", StringComparison.OrdinalIgnoreCase))
            {
                throw new ApiException("state must be 'Run' or 'Config'.", "INVALID_STATE");
            }

            string amsNetId = await sysManager.GetTargetNetIdAsync();

            using (var client = new AdsClient())
            {
                try
                {
                    client.Connect(amsNetId, 10000);

                    var newState = new StateInfo(
                        string.Equals(request.State, "Config", StringComparison.OrdinalIgnoreCase)
                            ? AdsState.Reconfig
                            : AdsState.Reset,
                        (ushort)0);
                    client.WriteControl(newState);

                    await Task.Delay(TimeSpan.FromSeconds(5));

                    StateInfo current = client.ReadState();

                    return new SetSystemStateResponse
                    {
                        RequestedState = request.State,
                        CurrentState = current.AdsState.ToString(),
                        AmsNetId = amsNetId
                    };
                }
                catch (ApiException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new ApiException("Failed to set system state: " + ex.Message, "SYSTEM_STATE_SET_FAILED");
                }
            }
        }
    }
}
