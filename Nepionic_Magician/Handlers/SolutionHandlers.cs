using System.Collections.Generic;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using Nepionic_Magician.Http;
using Nepionic_Magician.Options;
using Nepionic_Magician.Services;

namespace Nepionic_Magician.Handlers
{
    internal static class SolutionHandlers
    {
        private const string Base = ServerOptions.ApiPrefix + "/solution";

        public static void Register(Router router, TcSysManagerService sysManager, TcAdsService ads, TcProjectService project, TcBuildService build)
        {
            router.Register("POST", Base, async ctx =>
            {
                CreateSolutionRequest req = ctx.ReadBody<CreateSolutionRequest>();
                if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Path))
                {
                    throw new ApiException("Body fields 'name' and 'path' are required.", "NAME_REQUIRED");
                }

                CreateSolutionResponse result = await project.CreateSolutionAsync(req);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(CreateSolutionRequest), Response = typeof(CreateSolutionResponse) });

            router.Register("GET", Base, async ctx =>
            {
                SystemStatusResponse status = await sysManager.GetStatusAsync();
                return ApiResult.Ok(status);
            }, new RouteDoc { Response = typeof(SystemStatusResponse) });

            router.Register("GET", Base + "/tree", async ctx =>
            {
                string path = ctx.Query("path");
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ApiException("Query parameter 'path' is required.", "PATH_REQUIRED");
                }

                int depth = 2;
                string depthParam = ctx.Query("depth");
                if (!string.IsNullOrWhiteSpace(depthParam) && int.TryParse(depthParam, out int parsedDepth))
                {
                    depth = parsedDepth;
                }

                TreeNode result = await sysManager.GetTreeAsync(path, depth);
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(TreeNode), Query = new[] { "depth", "path" } });

            router.Register("GET", Base + "/tree/xml", async ctx =>
            {
                string path = ctx.Query("path");
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ApiException("Query parameter 'path' is required.", "PATH_REQUIRED");
                }

                string xml = await sysManager.GetTreeXmlAsync(path);
                return ApiResult.Ok(new { path, xml });
            }, new RouteDoc { Query = new[] { "path" } });

            router.Register("POST", Base + "/tasks", async ctx =>
            {
                CreateRealTimeTaskResponse result = await sysManager.CreateRealTimeTaskAsync(ctx.ReadBody<CreateRealTimeTaskRequest>());
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(CreateRealTimeTaskRequest), Response = typeof(CreateRealTimeTaskResponse) });

            router.Register("GET", Base + "/tasks", async ctx =>
            {
                RealTimeTaskListResponse result = await sysManager.ListRealTimeTasksAsync();
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(RealTimeTaskListResponse) });

            router.Register("GET", Base + "/tasks/{name}", async ctx =>
            {
                RealTimeTaskResponse result = await sysManager.GetRealTimeTaskAsync(ctx.RouteParams["name"]);
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(RealTimeTaskResponse) });

            router.Register("PUT", Base + "/tasks/{name}", async ctx =>
            {
                UpdateRealTimeTaskRequest req = ctx.ReadBody<UpdateRealTimeTaskRequest>();
                RealTimeTaskResponse result = await sysManager.UpdateRealTimeTaskAsync(ctx.RouteParams["name"], req);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(UpdateRealTimeTaskRequest), Response = typeof(RealTimeTaskResponse) });

            router.Register("DELETE", Base + "/tasks/{name}", async ctx =>
            {
                DeleteRealTimeTaskResponse result = await sysManager.DeleteRealTimeTaskAsync(ctx.RouteParams["name"]);
                return ApiResult.Ok(result);
            }, new RouteDoc { Response = typeof(DeleteRealTimeTaskResponse) });

            router.Register("PUT", Base + "/tree/rename", async ctx =>
            {
                string path = ctx.Query("path");
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ApiException("Query parameter 'path' is required.", "PATH_REQUIRED");
                }

                RenameTreeItemRequest req = ctx.ReadBody<RenameTreeItemRequest>();
                RenameTreeItemResponse result = await sysManager.RenameTreeItemAsync(path, req.Name);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(RenameTreeItemRequest), Response = typeof(RenameTreeItemResponse), Query = new[] { "path" } });

            router.Register("POST", Base + "/tree/move", async ctx =>
            {
                string path = ctx.Query("path");
                if (string.IsNullOrWhiteSpace(path))
                {
                    throw new ApiException("Query parameter 'path' is required.", "PATH_REQUIRED");
                }

                MoveTreeItemRequest req = ctx.ReadBody<MoveTreeItemRequest>();
                if (string.IsNullOrWhiteSpace(req.DestPath))
                {
                    throw new ApiException("Body field 'destPath' is required.", "DEST_PATH_REQUIRED");
                }

                MoveTreeItemResponse result = await sysManager.MoveTreeItemAsync(path, req.DestPath);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(MoveTreeItemRequest), Response = typeof(MoveTreeItemResponse), Query = new[] { "path" } });

            router.Register("GET", Base + "/state", async ctx =>
            {
                SystemStateResponse state = await ads.GetSystemStateAsync(sysManager);
                return ApiResult.Ok(state);
            }, new RouteDoc { Response = typeof(SystemStateResponse) });

            router.Register("PUT", Base + "/state", async ctx =>
            {
                SetSystemStateRequest req = ctx.ReadBody<SetSystemStateRequest>();
                SetSystemStateResponse result = await ads.SetSystemStateAsync(req, sysManager);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(SetSystemStateRequest), Response = typeof(SetSystemStateResponse) });

            router.Register("PUT", Base + "/target", async ctx =>
            {
                SetTargetRequest req = ctx.ReadBody<SetTargetRequest>();
                if (string.IsNullOrWhiteSpace(req.AmsNetId))
                {
                    throw new ApiException("Body field 'amsNetId' is required.", "AMS_NETID_REQUIRED");
                }

                await sysManager.SetTargetNetIdAsync(req.AmsNetId);
                return ApiResult.Ok(new SetTargetResponse { AmsNetId = req.AmsNetId });
            }, new RouteDoc { Request = typeof(SetTargetRequest), Response = typeof(SetTargetResponse) });

            router.Register("POST", Base + "/activate", async ctx =>
            {
                ActivateConfigurationRequest req = ctx.ReadBody<ActivateConfigurationRequest>();
                ActivateConfigurationResponse result = await sysManager.ActivateConfigurationAsync(req);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(ActivateConfigurationRequest), Response = typeof(ActivateConfigurationResponse) });

            router.Register("POST", Base + "/build", async ctx =>
            {
                BuildResponse result = await build.BuildSolutionAsync(ctx.ReadBody<BuildRequest>());
                return BuildResult(result);
            }, new RouteDoc { Request = typeof(BuildRequest), Response = typeof(BuildResponse) });

            router.Register("GET", Base + "/output", async ctx =>
            {
                List<string> names = await sysManager.ListOutputPanesAsync();
                return ApiResult.Ok(new OutputPaneListResponse { Names = names });
            }, new RouteDoc { Response = typeof(OutputPaneListResponse) });

            router.Register("GET", Base + "/output/{name}", async ctx =>
            {
                // Router doesn't decode path segments - "Build%20Order" must become "Build Order".
                string name = System.Uri.UnescapeDataString(ctx.RouteParams["name"]);
                string text = await sysManager.GetOutputPaneTextAsync(name);
                return ApiResult.Ok(new OutputPaneTextResponse { Name = name, Text = text });
            }, new RouteDoc { Response = typeof(OutputPaneTextResponse) });

            // Every project VS knows about, nested ones included (.tsproj, .tspproj, and the
            // .plcproj projects TwinCAT nests under them) - each addressable by projectGuid below.
            router.Register("GET", Base + "/projects", async ctx =>
            {
                HierarchyProjectListResponse result = await sysManager.GetHierarchyProjectsAsync();
                return ApiResult.Ok(result);
            }, new RouteDoc { Summary = "Every project VS knows about, nested ones included (.tsproj, .tspproj, and the .plcproj projects TwinCAT nests under them) - each addressable by projectGuid below.", Response = typeof(HierarchyProjectListResponse) });

            // {id} = project GUID, unique name without path separators (e.g. Dingo.tsproj), or a
            // name matching exactly one project. Unique names with '' or '..' don't survive as a
            // URL path segment (not decoded, and '..' gets normalized away) - use the GUID for those.
            router.Register("POST", Base + "/projects/{id}/build", async ctx =>
            {
                // Router doesn't decode path segments; clients encode a braced GUID as %7B...%7D.
                string id = System.Uri.UnescapeDataString(ctx.RouteParams["id"]);
                BuildResponse result = await build.BuildProjectAsync(id, ctx.ReadBody<BuildRequest>());
                return BuildResult(result);
            }, new RouteDoc { Summary = "{id} = project GUID, unique name without path separators (e.g. Dingo.tsproj), or a name matching exactly one project. Unique names with '' or '..' don't survive as a URL path segment (not decoded, and '..' gets normalized away) - use the GUID for those.", Request = typeof(BuildRequest), Response = typeof(BuildResponse) });

            router.Register("GET", Base + "/projects/plc", async ctx =>
            {
                List<string> names = await sysManager.ListPlcProjectNamesAsync();
                return ApiResult.Ok(new PlcProjectListResponse { Names = names });
            }, new RouteDoc { Response = typeof(PlcProjectListResponse) });

            router.Register("POST", Base + "/projects/plc", async ctx =>
            {
                CreateLibraryProjectRequest req = ctx.ReadBody<CreateLibraryProjectRequest>();
                CreateLibraryProjectResponse result = await project.AddLibraryProjectAsync(req);
                return ApiResult.Ok(result);
            }, new RouteDoc { Request = typeof(CreateLibraryProjectRequest), Response = typeof(CreateLibraryProjectResponse) });
        }

        /// <summary>Success/failure is the build manager's own verdict, not the (unreliable) Error List count.</summary>
        private static ApiResult BuildResult(BuildResponse result)
        {
            if (result.Succeeded)
            {
                return ApiResult.Ok(result);
            }

            return result.Cancelled
                ? ApiResult.Fail("Build was cancelled.", "BUILD_CANCELLED", result)
                : ApiResult.Fail("Build failed.", "BUILD_FAILED", result);
        }
    }
}
