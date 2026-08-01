namespace Nepionic_Magician.Options
{
    internal static class ServerOptions
    {
        /// <summary>0x4B1D = 19229. Hardcoded for v1; a Tools&gt;Options page can make this configurable later.
        /// This is only the PREFERRED starting port - HttpServer.Start increments from here if taken,
        /// so multiple concurrent VS instances each get their own port automatically.</summary>
        public const int PreferredPort = 0x4B1D;

        /// <summary>How many consecutive ports to try from PreferredPort before giving up.</summary>
        public const int MaxPortAttempts = 20;

        /// <summary>Shared prefix for every registered route, so a version bump is a one-line change.</summary>
        public const string ApiPrefix = "/api/v1";
    }
}
