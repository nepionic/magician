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

        public async Task<PlcLoginResponse> LoginAsync(string plcName, PlcLoginRequest request)
        {
            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ITcPlcOnline online = AsOnline(item);

            try
            {
                online.Login(PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_SILENT
                    | PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_FORCEDOWNLOAD
                    | PLC_LOGIN_FLAGS.PLC_LOGIN_FLAGS_FORCECOMPILECODE);
            }
            catch (Exception ex)
            {
                if (online.IsLoggedIn)
                {
                    return new PlcLoginResponse
                    {
                        Online = true,
                        Path = item.PathName,
                        Message = "Already logged into PLC runtime."
                    };
                }

                throw new ApiException("PLC login failed: " + ex.Message, "LOGIN_FAILED");
            }

            return new PlcLoginResponse
            {
                Online = true,
                Path = item.PathName,
                Message = "Logged into PLC runtime with program download (no dialogs)."
            };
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
                        online.Reset(PLC_RESET_TYPE.PLC_RESET_TYPE_Cold);
                        break;
                    default:
                        throw new ApiException("state must be 'Run', 'Stop', or 'Reset'.", "INVALID_STATE");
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

            return new SetPlcStateResponse
            {
                RequestedState = request.State,
                CurrentState = online.OnlineApplicationState.ToString()
            };
        }

        /// <summary>
        /// Builds a single PLC project via ITcPlcProject.CompileProject() - the real, PLC-scoped
        /// build entry point (confirmed via reflection over TCatSysManagerLib), as distinct from
        /// TcSysManagerService.BuildAsync which builds the whole VS/TcXaeShell project.
        /// CompileProject() has no clean/rebuild counterpart on this interface, so only target=build
        /// is supported here; unlike solution-level build, this is genuinely unverified against real
        /// hardware yet - retest before relying on it (see nepionic-magician skill notes).
        /// </summary>
        public async Task<BuildResponse> BuildAsync(string plcName, BuildRequest request)
        {
            string target = string.IsNullOrWhiteSpace(request.Target) ? "build" : request.Target.ToLowerInvariant();
            if (target != "build")
            {
                throw new ApiException(
                    "Only target=build is supported for a single PLC project - ITcPlcProject has no clean/rebuild " +
                    "counterpart to CompileProject(). Use POST /solution/build for a solution-wide clean/rebuild.",
                    "PLC_BUILD_TARGET_UNSUPPORTED");
            }

            ITcSmTreeItem item = await _sysManagerService.LookupPlcProjectNodeAsync(plcName);
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (!(item is ITcPlcProject plcProject))
            {
                // Fall back to the shallower PLC *instance* node (TIPC child) - the "<name> Project"
                // node above turned out NOT to implement ITcPlcProject when tested live, despite
                // being the node ITcPlcOnline/POUs/GVLs/DUTs all resolve through.
                ITcSmTreeItem plcInstance = await _sysManagerService.LookupPlcInstanceAsync(plcName);
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                if (!(plcInstance is ITcPlcProject fallbackProject))
                {
                    throw new ApiException("PLC project node does not support CompileProject.", "PLC_PROJECT_NOT_FOUND");
                }

                plcProject = fallbackProject;
            }

            HashSet<string> preExisting = await _sysManagerService.CaptureErrorSnapshotAsync();
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                plcProject.CompileProject();
            }
            catch (Exception ex)
            {
                throw new ApiException("PLC project build failed: " + ex.Message, "BUILD_FAILED");
            }

            return await _sysManagerService.DescribeBuildResultAsync(target, plcName, preExisting);
        }
    }
}
