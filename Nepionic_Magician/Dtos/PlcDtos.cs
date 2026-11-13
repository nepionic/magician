namespace Nepionic_Magician.Dtos
{
    public sealed class PlcLoginRequest
    {
        /// <summary>
        /// "auto" (default - online change if possible, otherwise TwinCAT downloads), "onlineChange"
        /// (refused if there is no application on the runtime; fails with ONLINE_CHANGE_NOT_POSSIBLE if
        /// TwinCAT downloaded anyway), "download" (FORCEDOWNLOAD - TwinCAT still transfers nothing when the
        /// runtime already has this code), or "none" (go online). See appliedMode for what happened.
        /// </summary>
        public string Mode { get; set; }
    }

    public sealed class PlcLoginResponse
    {
        public bool Online { get; set; }
        public string Path { get; set; }

        public string RequestedMode { get; set; }

        /// <summary>What TwinCAT actually did, detected from _AppInfo before/after: "onlineChange",
        /// "download", "none" (nothing transferred), or "unknown" (app info unreadable afterwards).</summary>
        public string AppliedMode { get; set; }

        /// <summary>"downloadEvent" (TwinCAT's AfterApplicationDownload KindOf - authoritative) or "appInfo" (fallback; cannot see a download that replaces an existing application).</summary>
        public string DetectionSource { get; set; }

        /// <summary>KindOf of every AfterApplicationDownload event raised during the login (Download / OnlineChange / BootProject).</summary>
        public System.Collections.Generic.List<string> DownloadEvents { get; set; }

        /// <summary>Why the download-event hook couldn't be attached, if it couldn't.</summary>
        public string DownloadEventError { get; set; }

        /// <summary>The PLC's TwinCAT_SystemInfoVarList._AppInfo before and after the login - supporting evidence.</summary>
        public PlcAppInfoDto Before { get; set; }
        public PlcAppInfoDto After { get; set; }

        public string Message { get; set; }
    }

    public sealed class PlcAppInfoDto
    {
        /// <summary>False if the application couldn't be read on its ADS port (normally: no application on the runtime).</summary>
        public bool Present { get; set; }
        public uint? OnlineChangeCount { get; set; }

        /// <summary>_AppInfo.AppTimestamp (PLC time, DT has no zone) - changed on an online change and on a download into an empty runtime, but NOT on a download replacing an existing application.</summary>
        public string AppTimestamp { get; set; }
        public string Error { get; set; }
    }

    public sealed class PlcLogoutResponse
    {
        public bool Online { get; set; }
        public string Message { get; set; }
    }

    public sealed class PlcStateResponse
    {
        public string AppState { get; set; }
        public string OpState { get; set; }
        public bool IsLoggedIn { get; set; }
    }

    public sealed class SetPlcStateRequest
    {
        public string State { get; set; }
    }

    public sealed class SetPlcStateResponse
    {
        public string RequestedState { get; set; }
        public string CurrentState { get; set; }

        /// <summary>Whether OnlineApplicationState reached the state the command should produce within ~3s.</summary>
        public bool ReachedExpectedState { get; set; }
    }
}
