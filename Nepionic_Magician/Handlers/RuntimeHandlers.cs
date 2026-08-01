using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using Nepionic_Magician.Http;
using Nepionic_Magician.Options;
using Nepionic_Magician.Services;

namespace Nepionic_Magician.Handlers
{
    internal static class RuntimeHandlers
    {
        private const string Base = ServerOptions.ApiPrefix + "/runtimes";

        public static void Register(Router router, RuntimeService runtime)
        {
            router.Register("POST", Base, async ctx =>
            {
                RuntimeStartResponse result = await runtime.StartAsync(ctx.ReadBody<RuntimeStartRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{name}", async ctx =>
            {
                RuntimeStatusResponse result = await runtime.GetStatusAsync(ctx.RouteParams["name"]);
                return ApiResult.Ok(result);
            });

            router.Register("DELETE", Base + "/{name}", async ctx =>
            {
                RuntimeStopResponse result = await runtime.StopAsync(ctx.RouteParams["name"]);
                return ApiResult.Ok(result);
            });
        }
    }
}
