namespace Nepionic_Magician.Dtos
{
    public sealed class PlcLoginRequest
    {
        /// <summary>
        /// "auto" (default - online change if possible, otherwise download, like the IDE's Login
        /// button), "onlineChange" (online change only, fails if not possible), "download" (always a
        /// full download), or "none" (go online without transferring anything).
        /// </summary>
        public string Mode { get; set; }
    }

    public sealed class PlcLoginResponse
    {
        public bool Online { get; set; }
        public string Path { get; set; }

        /// <summary>What was actually done: "onlineChange", "download", or "none".</summary>
        public string AppliedMode { get; set; }

        public string Message { get; set; }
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
    }
}
