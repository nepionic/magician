namespace Nepionic_Magician.Dtos
{
    public sealed class PlcLoginRequest
    {
    }

    public sealed class PlcLoginResponse
    {
        public bool Online { get; set; }
        public string Path { get; set; }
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
