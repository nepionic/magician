using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using Nepionic_Magician.Http;
using Nepionic_Magician.Options;
using Nepionic_Magician.Services;

namespace Nepionic_Magician.Handlers
{
    internal static class DebuggerHandlers
    {
        private const string Base = ServerOptions.ApiPrefix + "/debugger";

        public static void Register(Router router, TcDebuggerService debugger)
        {
            router.Register("GET", Base, async ctx =>
            {
                DebuggerStatusResponse result = await debugger.GetStatusAsync();
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(DebuggerStatusResponse) });

            router.Register("POST", Base + "/action", async ctx =>
            {
                string action = ctx.Query("action");
                string result = await debugger.TryDebugActionAsync(action);
                return ApiResult.Ok(new { action, result });
            }, new RouteDoc { Query = new[] { "action" } });

            router.Register("GET", Base + "/cds-commands", async ctx =>
            {
                CdsCommandListResponse result = await debugger.ListCdsCommandGuidsAsync();
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(CdsCommandListResponse) });

            router.Register("POST", Base + "/cds-command", async ctx =>
            {
                string name = ctx.Query("name");
                CdsCommandResponse result = await debugger.TryExecCdsCommandAsync(name);
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(CdsCommandResponse), Query = new[] { "name" } });

            router.Register("GET", Base + "/open-document", async ctx =>
            {
                string path = ctx.Query("path");
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ApiException("Query parameter 'path' is required.", "PATH_REQUIRED");
                }

                OpenDocumentDiagnosticResponse result = await debugger.OpenDocumentDiagnosticAsync(path);
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(OpenDocumentDiagnosticResponse), Query = new[] { "path" } });

            router.Register("POST", Base + "/command-trace", async ctx =>
            {
                CommandTraceResponse result = await debugger.StartCommandTraceAsync();
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(CommandTraceResponse) });

            router.Register("GET", Base + "/command-trace", ctx =>
            {
                return System.Threading.Tasks.Task.FromResult(ApiResult.Ok(debugger.GetCommandTrace()));
            }, new RouteDoc { Response = typeof(CommandTraceResponse) });

            router.Register("DELETE", Base + "/command-trace", async ctx =>
            {
                CommandTraceResponse result = await debugger.StopCommandTraceAsync();
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(CommandTraceResponse) });

            router.Register("GET", Base + "/assemblies", ctx =>
            {
                LoadedAssemblyListResponse result = debugger.ListLoadedAssemblies(ctx.Query("filter"));
                return System.Threading.Tasks.Task.FromResult(ApiResult.Ok(result));
            }, new RouteDoc { Response = typeof(LoadedAssemblyListResponse), Query = new[] { "filter" } });

            router.Register("GET", Base + "/dte-commands", async ctx =>
            {
                DteCommandListResponse result = await debugger.ListDteCommandsAsync(ctx.Query("filter"));
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(DteCommandListResponse), Query = new[] { "filter" } });

            router.Register("POST", Base + "/dte-command", async ctx =>
            {
                string name = ctx.Query("name");
                string args = ctx.Query("args");
                string result = await debugger.ExecuteDteCommandAsync(name, args);
                return ApiResult.Ok(new { name, args, result });
            }, new RouteDoc { Query = new[] { "args", "name" } });

            router.Register("GET", Base + "/open-document/assembly", async ctx =>
            {
                AssemblyInfoResponse result = await debugger.GetOpenDocumentAssemblyInfoAsync();
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(AssemblyInfoResponse) });
        }
    }
}
