using Nepionic_Magician.Dtos;
using Nepionic_Magician.Api;
using Nepionic_Magician.Http;
using Nepionic_Magician.Options;
using Nepionic_Magician.Services;

namespace Nepionic_Magician.Handlers
{
    /// <summary>IDE-process-level operations (as opposed to /solution, which is about what's loaded in it).</summary>
    internal static class IdeHandlers
    {
        private const string Base = ServerOptions.ApiPrefix + "/ide";

        public static void Register(Router router, TcSysManagerService sysManager)
        {
            // What is running: version, git commit the build came from, host IDE, TwinCAT PLC build.
            router.Register("GET", ServerOptions.ApiPrefix + "/version", async ctx =>
            {
                VersionResponse result = await sysManager.GetVersionAsync(ctx.HttpContext.Request.Url.Port);
                return ApiResult.Ok(result);
            }, new RouteDoc { Summary = "What is running: version, git commit the build came from, host IDE, TwinCAT PLC build.", Response = typeof(VersionResponse) });

            // Save All, then close the main window exactly as its close button does. The response is
            // sent before the window closes; poll the process (or the port) to know when it's gone.
            router.Register("POST", Base + "/close", async ctx =>
            {
                CloseIdeRequest req = ctx.ReadBody<CloseIdeRequest>();
                CloseIdeResponse result = await sysManager.CloseIdeAsync(req.SaveAll);
                return ApiResult.Ok(result);
            }, new RouteDoc { Summary = "Save All, then close the main window exactly as its close button does. The response is sent before the window closes; poll the process (or the port) to know when it's gone.", Request = typeof(CloseIdeRequest), Response = typeof(CloseIdeResponse) });
        }
    }
}
