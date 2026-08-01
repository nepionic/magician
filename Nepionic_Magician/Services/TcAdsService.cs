using System;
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

            IAdsSymbolLoader loader = await TcAdsSymbolHelper.GetSymbolLoaderAsync(client);
            var result = await loader.GetSymbolsAsync(CancellationToken.None);

            foreach (DynamicSymbol symbol in result.Symbols)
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
                        Comment = symbol.Comment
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
