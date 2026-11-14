using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using Nepionic_Magician.Http;
using Nepionic_Magician.Options;
using Nepionic_Magician.Services;

namespace Nepionic_Magician.Handlers
{
    internal static class AdsHandlers
    {
        private const string Base = ServerOptions.ApiPrefix + "/ads";

        public static void Register(Router router, TcAdsService ads, TcSysManagerService sysManager)
        {
            router.Register("POST", Base + "/connection", async ctx =>
            {
                AdsConnectRequest req = ctx.ReadBody<AdsConnectRequest>();
                AdsConnectResponse result = await ads.ConnectAsync(req, sysManager);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(AdsConnectRequest), Response = typeof(AdsConnectResponse) });

            router.Register("GET", Base + "/connection", ctx => System.Threading.Tasks.Task.FromResult(ApiResult.Ok(ads.GetConnectionStatus())), new RouteDoc { Response = typeof(AdsConnectionStatusResponse) });

            router.Register("DELETE", Base + "/connection", async ctx =>
            {
                DisconnectResponse result = await ads.DisconnectAsync();
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(DisconnectResponse) });

            router.Register("GET", Base + "/symbols", async ctx =>
            {
                string filter = ctx.Query("filter");
                SymbolListResponse result = await ads.GetSymbolsAsync(filter);
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(SymbolListResponse), Query = new[] { "filter" } });

            router.Register("GET", Base + "/rpc", async ctx =>
            {
                RpcMethodListResponse result = await ads.ListRpcMethodsAsync(ctx.Query("path"));
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(RpcMethodListResponse), Query = new[] { "path" } });

            router.Register("POST", Base + "/rpc", async ctx =>
            {
                RpcInvokeResponse result = await ads.InvokeRpcAsync(ctx.ReadBody<RpcInvokeRequest>());
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(RpcInvokeRequest), Response = typeof(RpcInvokeResponse) });

            router.Register("GET", Base + "/variables", async ctx =>
            {
                string path = ctx.Query("path");
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ApiException("Query parameter 'path' is required.", "PATH_REQUIRED");
                }

                ReadVariableResponse result = await ads.ReadVariableAsync(path);
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(ReadVariableResponse), Query = new[] { "path" } });

            router.Register("PUT", Base + "/variables", async ctx =>
            {
                WriteVariableRequest req = ctx.ReadBody<WriteVariableRequest>();
                if (string.IsNullOrWhiteSpace(req.Path))
                {
                    throw new ApiException("Body field 'path' is required.", "PATH_REQUIRED");
                }

                WriteVariableResponse result = await ads.WriteVariableAsync(req);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(WriteVariableRequest), Response = typeof(WriteVariableResponse) });
        }
    }
}
