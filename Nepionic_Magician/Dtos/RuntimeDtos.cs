namespace Nepionic_Magician.Dtos
{
    public sealed class RuntimeStartRequest
    {
        public string Name { get; set; }
        public string AmsNetId { get; set; }
    }

    public sealed class RuntimeStartResponse
    {
        public string Name { get; set; }
        public bool Started { get; set; }
        public int Pid { get; set; }
        public bool Bootstrapped { get; set; }
        public string ConfigDir { get; set; }
        public string Message { get; set; }
    }

    public sealed class RuntimeStatusResponse
    {
        public string Name { get; set; }
        public bool Running { get; set; }
        public int Pid { get; set; }
        public string CommandLine { get; set; }
    }

    public sealed class RuntimeStopResponse
    {
        public string Name { get; set; }
        public bool Stopped { get; set; }
        public string Message { get; set; }
    }
}
