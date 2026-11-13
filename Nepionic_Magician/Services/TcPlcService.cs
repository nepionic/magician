using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using TCatSysManagerLib;

namespace Nepionic_Magician.Services
{
    /// <summary>
    /// PLC runtime login/logout/run-state control via ITcPlcOnline - a native automation-interface
    /// COM call, not ADS. This is a deliberate improvement over the (buggy) PowerShell module, which
    /// used a numeric Login() flag ("3") that does not match the real PLC_LOGIN_FLAGS enum
    /// (REGULAR=1, FORCEONLINECHANGE=2, FORCEDOWNLOAD=4, FORCECOMPILECODE=16, SILENT=256) and drove
    /// run/stop/reset over raw ADS instead of the interface TwinCAT exposes for exactly this purpose.
    /// All members run on the VS UI/STA thread - ITcSmTreeItem/ITcPlcOnline are COM objects.
    /// </summary>
    internal sealed class TcPlcService
    {
        private readonly TcSysManagerService _sysManagerService;

        public TcPlcService(TcSysManagerService sysManagerService)
        {
            _sysManagerService = sysManagerService;
        }

        private static ITcPlcOnline AsOnline(ITcSmTreeItem item)
        {
            if (!(item is ITcPlcOnline online))
            {
                throw new ApiException("PLC project node does not support online operations.", "PLC_PROJECT_NOT_FOUND");
            }

            return online;
        }

        // Every login compiles first and never shows a dialog; the mode only decides the transfer flag.
        private const PLC_LOGIN_FLAGS BaseLoginFlags =
            PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_SILENT | PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_FORCECOMPILECODE;

        /// <summary>
        /// Login with a transfer mode, reporting what TwinCAT ACTUALLY did (appliedMode) rather than
        /// what was asked - verified live against UmRT that the flags don't determine it:
        ///  - unchanged code: no transfer at all, even with FORCEDOWNLOAD (the PLC kept running);
        ///  - FORCEONLINECHANGE with no application on the runtime: TwinCAT silently does a full
        ///    download - Login() does NOT throw;
        ///  - FORCEONLINECHANGE with an online-change-capable edit: online change.
        /// So the result is detected from the PLC's own TwinCAT_SystemInfoVarList._AppInfo, read over
        /// ADS before and after: application appeared -> download; OnlineChangeCnt increased -> online
        /// change; AppTimestamp changed without that -> download; nothing changed -> none.
        ///
        /// "auto" (default) and "onlineChange" both use FORCEONLINECHANGE (TwinCAT itself falls back
        /// to a download when it must). "onlineChange" refuses up front when there is no application on
        /// the runtime, and fails with ONLINE_CHANGE_NOT_POSSIBLE if TwinCAT downloaded anyway - the
        /// download has then already happened, which the error says. "download" uses FORCEDOWNLOAD;
        /// "none" just goes online. An open session is logged off first (Logoff does not stop the PLC).
        /// </summary>
        public async Task<PlcLoginResponse> LoginAsync(string plcName, PlcLoginRequest request)
        {
            string mode = string.IsNullOrWhiteSpace(request?.Mode) ? "auto" : request.Mode.Trim().ToLowerInvariant();
            if (mode != "auto" && mode != "onlinechange" && mode != "download" && mode != "none")
            {
                throw new ApiException("mode must be 'auto', 'onlineChange', 'download', or 'none'.", "INVALID_LOGIN_MODE");
            }

            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            ITcSmTreeItem instance = await _sysManagerService.LookupPlcInstanceAsync(plcName);
            string netId = await _sysManagerService.GetTargetNetIdAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ITcPlcOnline online = AsOnline(item);

            int adsPort = (instance as ITcPlcProjectInternal)?.AdsPort ?? (item as ITcPlcProjectInternal)?.AdsPort ?? 0;
            if (adsPort == 0)
            {
                throw new ApiException($"Could not determine the ADS port of PLC project '{plcName}'.", "PLC_ADS_PORT_UNKNOWN");
            }

            if (online.IsLoggedIn && mode == "none")
            {
                return new PlcLoginResponse
                {
                    Online = true,
                    Path = item.PathName,
                    RequestedMode = mode,
                    AppliedMode = "none",
                    Message = "Already logged into PLC runtime."
                };
            }

            PlcAppInfo before = await ReadAppInfoAsync(netId, adsPort);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (mode == "onlinechange" && !before.Present)
            {
                throw new ApiException(
                    $"Online change not possible: no application on the runtime ({netId}:{adsPort}: {before.Error}). TwinCAT would download instead - use mode 'download' or 'auto'.",
                    "ONLINE_CHANGE_NOT_POSSIBLE");
            }

            if (online.IsLoggedIn)
            {
                Logoff(online);
            }

            PLC_LOGIN_FLAGS transfer = mode == "download" ? PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_FORCEDOWNLOAD
                : mode == "none" ? PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_REGULAR
                : PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_FORCEONLINECHANGE;

            var downloadEvents = new DownloadEventRecorder(item);
            bool fellBackToDownload = false;
            try
            {
                Login(online, transfer, "LOGIN_FAILED");

                // Login() can return WITHOUT going online (verified live: FORCEONLINECHANGE after the
                // runtime's application was restarted from its boot project - no transfer, no session,
                // no error). For auto that means an online change wasn't possible: download instead.
                if (!online.IsLoggedIn && mode == "auto")
                {
                    Login(online, PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_FORCEDOWNLOAD, "LOGIN_FAILED");
                    fellBackToDownload = true;
                }
            }
            finally
            {
                downloadEvents.Detach();
            }

            if (!online.IsLoggedIn)
            {
                throw mode == "onlinechange"
                    ? new ApiException("Online change not possible: TwinCAT did not log in and transferred nothing. Use mode 'download' or 'auto'.", "ONLINE_CHANGE_NOT_POSSIBLE")
                    : new ApiException($"TwinCAT returned from the login (mode '{mode}') without going online; nothing was transferred. Most often the PLC project doesn't compile - build it and check for errors.", "LOGIN_NOT_ESTABLISHED");
            }

            PlcAppInfo after = await ReadAppInfoAsync(netId, adsPort);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            // Primary evidence: TwinCAT's own AfterApplicationDownload event (KindOf = Download /
            // OnlineChange). _AppInfo is the fallback - it does NOT change when a download replaces an
            // existing application (verified live), so on its own it reads such a download as "none".
            string applied;
            string source;
            if (downloadEvents.Attached)
            {
                source = "downloadEvent";
                applied = downloadEvents.Kinds.Contains("Download") ? "download"
                    : downloadEvents.Kinds.Contains("OnlineChange") ? "onlineChange"
                    : "none";
            }
            else
            {
                source = "appInfo";
                applied = DetectTransfer(before, after);
            }

            var response = new PlcLoginResponse
            {
                Online = online.IsLoggedIn,
                Path = item.PathName,
                RequestedMode = mode,
                AppliedMode = applied,
                DetectionSource = source,
                DownloadEvents = downloadEvents.Kinds,
                DownloadEventError = downloadEvents.Error,
                Before = before.ToDto(),
                After = after.ToDto(),
                Message = applied == "onlineChange" ? "Logged in; TwinCAT performed an online change."
                    : applied == "download" ? "Logged in; TwinCAT performed a full download (variables re-initialised)."
                    : applied == "none" ? "Logged in; nothing was transferred (the runtime already had this code)."
                    : "Logged in; could not read the application info afterwards, so what was transferred is unknown."
            };

            if (fellBackToDownload)
            {
                response.Message += " (An online change login didn't get online, so this fell back to a download.)";
            }

            if (mode == "onlinechange" && applied == "download")
            {
                throw new ApiException(
                    "Online change not possible: TwinCAT performed a full download instead (variables re-initialised). It has already happened.",
                    "ONLINE_CHANGE_NOT_POSSIBLE",
                    response);
            }

            return response;
        }

        /// <summary>
        /// Records CODESYS's AfterApplicationDownload events while a Login() runs - on the online
        /// MANAGER (IOnlineManager2, OnlineWin.dll), which raises them for any application, taken from
        /// _3S.CoDeSys.Core.SystemInstances.OnlineMgr (SystemInstances.dll). The PLC project node can't
        /// be used: it is a native COM object (System.__ComObject), not the managed TcProjectItemAdapter.
        /// ITcPlcOnline.Login runs LoginSelectedApplicationCommand.ExecuteBatch synchronously, so the
        /// events fire inside the call, on this thread, and only one login runs at a time. All by
        /// reflection, so nothing binds to a specific TwinCAT build; if a step fails, Attached stays
        /// false and Error says why, and the caller falls back to _AppInfo.
        /// </summary>
        private sealed class DownloadEventRecorder
        {
            private readonly object _application;
            private readonly System.Reflection.EventInfo _event;
            private readonly Delegate _handler;

            public bool Attached { get; private set; }
            public string Error { get; private set; }
            public List<string> Kinds { get; } = new List<string>();

            public DownloadEventRecorder(object projectNode)
            {
                try
                {
                    Type systemInstances = null;
                    foreach (System.Reflection.Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        systemInstances = assembly.GetType("_3S.CoDeSys.Core.SystemInstances", false);
                        if (systemInstances != null)
                        {
                            break;
                        }
                    }

                    if (systemInstances == null)
                    {
                        Error = "_3S.CoDeSys.Core.SystemInstances is not loaded.";
                        return;
                    }

                    _application = systemInstances.GetProperty("OnlineMgrOrNull")?.GetValue(null);
                    if (_application == null)
                    {
                        Error = "SystemInstances.OnlineMgrOrNull is null.";
                        return;
                    }

                    Type itf = Array.Find(_application.GetType().GetInterfaces(), t => t.Name == "IOnlineManager2");
                    _event = itf?.GetEvent("AfterApplicationDownload");
                    if (_event == null)
                    {
                        Error = $"No IOnlineManager2.AfterApplicationDownload on {_application.GetType().FullName}.";
                        return;
                    }

                    // (object, EventArgs) binds to (object, OnlineEventArgs) by parameter contravariance.
                    _handler = Delegate.CreateDelegate(_event.EventHandlerType, this, GetType().GetMethod(nameof(OnAfterDownload)));
                    _event.AddEventHandler(_application, _handler);
                    Attached = true;
                }
                catch (Exception ex)
                {
                    Error = (ex.InnerException ?? ex).Message;
                    Attached = false;
                }
            }

            public void OnAfterDownload(object sender, EventArgs e)
            {
                try
                {
                    object kind = e?.GetType().GetProperty("KindOf")?.GetValue(e);
                    object failure = e?.GetType().GetProperty("DownloadException")?.GetValue(e);
                    Kinds.Add((kind?.ToString() ?? "Unknown") + (failure is Exception ex ? " (failed: " + ex.Message + ")" : ""));
                }
                catch
                {
                    Kinds.Add("Unknown");
                }
            }

            public void Detach()
            {
                if (Attached)
                {
                    try
                    {
                        _event.RemoveEventHandler(_application, _handler);
                    }
                    catch
                    {
                        // best effort - the recorder is discarded either way
                    }
                }
            }
        }

        private static string DetectTransfer(PlcAppInfo before, PlcAppInfo after)
        {
            if (!after.Present)
            {
                return "unknown";
            }

            if (!before.Present)
            {
                return "download";
            }

            if (after.OnlineChangeCount > before.OnlineChangeCount)
            {
                return "onlineChange";
            }

            if (after.AppTimestamp != before.AppTimestamp || after.OnlineChangeCount < before.OnlineChangeCount)
            {
                return "download";
            }

            return "none";
        }

        private sealed class PlcAppInfo
        {
            public bool Present;
            public uint OnlineChangeCount;
            public uint AppTimestamp;
            public string Error;

            public PlcAppInfoDto ToDto()
            {
                return new PlcAppInfoDto
                {
                    Present = Present,
                    OnlineChangeCount = Present ? OnlineChangeCount : (uint?)null,
                    AppTimestamp = Present ? DateTimeOffset.FromUnixTimeSeconds(AppTimestamp).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss") : null,
                    Error = Error
                };
            }
        }

        /// <summary>
        /// Reads _AppInfo.OnlineChangeCnt / AppTimestamp (DT = seconds since 1970) on a private,
        /// short-lived ADS connection, off the UI thread - independent of the shared /ads/connection.
        /// Any failure (most commonly: no application on that port) reads as Present=false.
        /// </summary>
        private static Task<PlcAppInfo> ReadAppInfoAsync(string netId, int port)
        {
            return Task.Run(() =>
            {
                try
                {
                    using (var client = new TwinCAT.Ads.AdsClient())
                    {
                        client.Timeout = 2000;
                        client.Connect(netId, port);
                        return new PlcAppInfo
                        {
                            Present = true,
                            OnlineChangeCount = ReadUInt(client, "TwinCAT_SystemInfoVarList._AppInfo.OnlineChangeCnt"),
                            AppTimestamp = ReadUInt(client, "TwinCAT_SystemInfoVarList._AppInfo.AppTimestamp")
                        };
                    }
                }
                catch (Exception ex)
                {
                    return new PlcAppInfo { Present = false, Error = ex.Message };
                }
            });
        }

        private static uint ReadUInt(TwinCAT.Ads.AdsClient client, string symbol)
        {
            uint handle = client.CreateVariableHandle(symbol);
            try
            {
                return (uint)client.ReadAny(handle, typeof(uint));
            }
            finally
            {
                client.DeleteVariableHandle(handle);
            }
        }

        private static void Login(ITcPlcOnline online, PLC_LOGIN_FLAGS transferFlag, string errorCode)
        {
            try
            {
                online.Login(BaseLoginFlags | transferFlag);
            }
            catch (Exception ex)
            {
                throw new ApiException("PLC login failed: " + ex.Message, errorCode);
            }
        }

        private static void Logoff(ITcPlcOnline online)
        {
            try
            {
                online.Logoff();
            }
            catch (Exception ex)
            {
                throw new ApiException("Logging off the existing PLC session failed: " + ex.Message, "LOGOUT_FAILED");
            }
        }

        public async Task<PlcLogoutResponse> LogoutAsync(string plcName)
        {
            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ITcPlcOnline online = AsOnline(item);

            try
            {
                online.Logoff();
            }
            catch (Exception ex)
            {
                throw new ApiException("PLC logout failed: " + ex.Message, "LOGOUT_FAILED");
            }

            return new PlcLogoutResponse { Online = false, Message = "Logged out of PLC runtime." };
        }

        public async Task<PlcStateResponse> GetStateAsync(string plcName)
        {
            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ITcPlcOnline online = AsOnline(item);

            return new PlcStateResponse
            {
                AppState = online.OnlineApplicationState.ToString(),
                OpState = online.OnlineOperationState.ToString(),
                IsLoggedIn = online.IsLoggedIn
            };
        }

        public async Task<SetPlcStateResponse> SetStateAsync(string plcName, SetPlcStateRequest request)
        {
            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ITcPlcOnline online = AsOnline(item);

            // Start/Stop/Reset do nothing without a session - and ResetOrigin's completion check (being
            // logged out afterwards) would then read as success. Refuse instead (both seen live).
            if (!online.IsLoggedIn)
            {
                throw new ApiException($"PLC project '{plcName}' is not logged in; log in first (POST .../session).", "PLC_NOT_LOGGED_IN");
            }

            try
            {
                switch (request.State?.ToLowerInvariant())
                {
                    case "run":
                        online.Start();
                        break;
                    case "stop":
                        online.Stop();
                        break;
                    case "reset":
                    case "resetcold":
                        online.Reset(PLC_RESET_TYPE.PLC_RESET_TYPE_Cold);
                        break;
                    case "resetorigin":
                        online.Reset(PLC_RESET_TYPE.PLC_RESET_TYPE_Origin);
                        break;
                    default:
                        throw new ApiException(
                            "state must be 'Run', 'Stop', 'ResetCold' (alias 'Reset'), or 'ResetOrigin'.",
                            "INVALID_STATE");
                }
            }
            catch (ApiException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new ApiException("Failed to set PLC state: " + ex.Message, "STATE_SET_FAILED");
            }

            // OnlineApplicationState lags the command (observed live: read straight after Start() still
            // said STOP while the PLC was already counting), so wait briefly for the expected state.
            // ResetCold leaves the application stopped; ResetOrigin removes it from the runtime and logs
            // the IDE out (both observed live) - after which OnlineApplicationState is no longer updated
            // and keeps whatever it last was (seen: RUN), so for ResetOrigin being logged out is the
            // completion signal.
            string state = request.State.ToLowerInvariant();
            PLC_APPSTATE expected = state == "run" ? PLC_APPSTATE.PLC_APPSTATE_RUN
                : state == "resetorigin" ? PLC_APPSTATE.PLC_APPSTATE_NONE
                : PLC_APPSTATE.PLC_APPSTATE_STOP;
            bool reached = false;
            for (int attempt = 0; attempt < 30; attempt++)
            {
                if (online.OnlineApplicationState == expected || (state == "resetorigin" && !online.IsLoggedIn))
                {
                    reached = true;
                    break;
                }

                await Task.Delay(100);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            }

            return new SetPlcStateResponse
            {
                RequestedState = request.State,
                CurrentState = online.IsLoggedIn ? online.OnlineApplicationState.ToString() : "LOGGED_OUT",
                ReachedExpectedState = reached
            };
        }
    }
}
