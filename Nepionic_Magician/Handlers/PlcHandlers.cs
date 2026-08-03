using System;
using Nepionic_Magician.Api;
using Nepionic_Magician.Dtos;
using Nepionic_Magician.Http;
using Nepionic_Magician.Options;
using Nepionic_Magician.Services;

namespace Nepionic_Magician.Handlers
{
    /// <summary>
    /// Every route here operates on one specific PLC project inside the solution, addressed by name
    /// as a path segment (/solution/projects/plc/{plcName}/...) rather than the old flat /plc/* +
    /// optional plcProjectPath query-string escape hatch - a solution can contain more than one PLC
    /// project (and, longer-term, non-PLC project types like Safety/NC), so the resource hierarchy
    /// now mirrors that instead of assuming a single implicit PLC project.
    /// </summary>
    internal static class PlcHandlers
    {
        private const string Base = ServerOptions.ApiPrefix + "/solution/projects/plc";

        public static void Register(Router router, TcPlcService plc, TcPlcCodeService code)
        {
            router.Register("POST", Base + "/{plcName}/session", async ctx =>
            {
                PlcLoginRequest req = ctx.ReadBody<PlcLoginRequest>();
                PlcLoginResponse result = await plc.LoginAsync(ctx.RouteParams["plcName"], req);
                return ApiResult.Ok(result);
            });

            router.Register("DELETE", Base + "/{plcName}/session", async ctx =>
            {
                PlcLogoutResponse result = await plc.LogoutAsync(ctx.RouteParams["plcName"]);
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/state", async ctx =>
            {
                PlcStateResponse result = await plc.GetStateAsync(ctx.RouteParams["plcName"]);
                return ApiResult.Ok(result);
            });

            router.Register("PUT", Base + "/{plcName}/state", async ctx =>
            {
                SetPlcStateRequest req = ctx.ReadBody<SetPlcStateRequest>();
                SetPlcStateResponse result = await plc.SetStateAsync(ctx.RouteParams["plcName"], req);
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/build", async ctx =>
            {
                BuildRequest req = ctx.ReadBody<BuildRequest>();
                BuildResponse result = await plc.BuildAsync(ctx.RouteParams["plcName"], req);
                return result.Errors == 0
                    ? ApiResult.Ok(result)
                    : ApiResult.Fail($"Build failed with {result.Errors} error(s).", "BUILD_FAILED", result);
            });

            router.Register("POST", Base + "/{plcName}/libraries", async ctx =>
            {
                AddLibraryReferenceRequest req = ctx.ReadBody<AddLibraryReferenceRequest>();
                AddLibraryReferenceResponse result = await code.AddLibraryReferenceAsync(ctx.RouteParams["plcName"], req);
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/xml", async ctx =>
            {
                string xml = await code.GetProjectRawXmlAsync(ctx.RouteParams["plcName"]);
                return ApiResult.Ok(new { xml });
            });

            router.Register("GET", Base + "/{plcName}/metadata", async ctx =>
            {
                PlcProjectMetadataResponse result = await code.GetProjectMetadataAsync(ctx.RouteParams["plcName"]);
                return ApiResult.Ok(result);
            });

            router.Register("PUT", Base + "/{plcName}/metadata", async ctx =>
            {
                SetPlcProjectMetadataRequest req = ctx.ReadBody<SetPlcProjectMetadataRequest>();
                SetPlcProjectMetadataResponse result = await code.SetProjectMetadataAsync(ctx.RouteParams["plcName"], req);
                return ApiResult.Ok(result);
            });

            // --- POUs ---

            router.Register("POST", Base + "/{plcName}/pous", async ctx =>
            {
                CreatePouResponse result = await code.CreatePouAsync(ctx.RouteParams["plcName"], ctx.ReadBody<CreatePouRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/pous/{name}", async ctx =>
            {
                PouCodeResponse result = await code.GetPouCodeAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            router.Register("PUT", Base + "/{plcName}/pous/{name}", async ctx =>
            {
                SetPouCodeRequest req = ctx.ReadBody<SetPouCodeRequest>();
                SetPouCodeResponse result = await code.SetPouCodeAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/pous/{name}/methods", async ctx =>
            {
                CreateMethodResponse result = await code.CreateMethodAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), ctx.ReadBody<CreateMethodRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/pous/{name}/source", async ctx =>
            {
                PouSourceResponse result = await code.GetPouSourceAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"));

                if (string.Equals(ctx.Query("format"), "text", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.WriteRawText("// " + result.Path + "\n\n" + result.Source);
                    return ApiResult.Ok(result);
                }

                return ApiResult.Ok(result);
            });

            router.Register("PUT", Base + "/{plcName}/pous/{name}/source", async ctx =>
            {
                SetPouSourceRequest req = ctx.ReadBody<SetPouSourceRequest>();
                SetPouSourceResponse result = await code.SetPouSourceAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/pous/{name}/properties", async ctx =>
            {
                CreatePropertyResponse result = await code.CreatePropertyAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), ctx.ReadBody<CreatePropertyRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/pous/{name}/properties/{propertyName}/get", async ctx =>
            {
                CreatePropertyAccessorResponse result = await code.CreatePropertyAccessorAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.RouteParams["propertyName"], ctx.Query("folderPath"), "Get");
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/pous/{name}/properties/{propertyName}/set", async ctx =>
            {
                CreatePropertyAccessorResponse result = await code.CreatePropertyAccessorAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.RouteParams["propertyName"], ctx.Query("folderPath"), "Set");
                return ApiResult.Ok(result);
            });

            // --- GVLs ---

            router.Register("POST", Base + "/{plcName}/gvls", async ctx =>
            {
                CreateGvlResponse result = await code.CreateGvlAsync(ctx.RouteParams["plcName"], ctx.ReadBody<CreateGvlRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/gvls/{name}", async ctx =>
            {
                GvlCodeResponse result = await code.GetGvlCodeAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            router.Register("PUT", Base + "/{plcName}/gvls/{name}", async ctx =>
            {
                SetGvlCodeRequest req = ctx.ReadBody<SetGvlCodeRequest>();
                SetGvlCodeResponse result = await code.SetGvlCodeAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            // --- DUTs ---

            router.Register("POST", Base + "/{plcName}/duts", async ctx =>
            {
                CreateDutResponse result = await code.CreateDutAsync(ctx.RouteParams["plcName"], ctx.ReadBody<CreateDutRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/duts/{name}", async ctx =>
            {
                DutCodeResponse result = await code.GetDutCodeAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            router.Register("PUT", Base + "/{plcName}/duts/{name}", async ctx =>
            {
                SetDutCodeRequest req = ctx.ReadBody<SetDutCodeRequest>();
                SetDutCodeResponse result = await code.SetDutCodeAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            // --- Folders ---

            router.Register("POST", Base + "/{plcName}/folders", async ctx =>
            {
                CreateFolderResponse result = await code.CreateFolderAsync(ctx.RouteParams["plcName"], ctx.ReadBody<CreateFolderRequest>());
                return ApiResult.Ok(result);
            });

            // --- Interfaces ---

            router.Register("POST", Base + "/{plcName}/interfaces", async ctx =>
            {
                CreateInterfaceResponse result = await code.CreateInterfaceAsync(ctx.RouteParams["plcName"], ctx.ReadBody<CreateInterfaceRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/interfaces/{name}", async ctx =>
            {
                InterfaceCodeResponse result = await code.GetInterfaceCodeAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            router.Register("PUT", Base + "/{plcName}/interfaces/{name}", async ctx =>
            {
                SetInterfaceCodeRequest req = ctx.ReadBody<SetInterfaceCodeRequest>();
                SetInterfaceCodeResponse result = await code.SetInterfaceCodeAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/interfaces/{name}/methods", async ctx =>
            {
                CreateMethodResponse result = await code.CreateInterfaceMethodAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), ctx.ReadBody<CreateMethodRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/interfaces/{name}/properties", async ctx =>
            {
                CreatePropertyResponse result = await code.CreateInterfacePropertyAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), ctx.ReadBody<CreatePropertyRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/interfaces/{name}/properties/{propertyName}/get", async ctx =>
            {
                CreatePropertyAccessorResponse result = await code.CreateInterfacePropertyAccessorAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.RouteParams["propertyName"], ctx.Query("folderPath"), "Get");
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/interfaces/{name}/properties/{propertyName}/set", async ctx =>
            {
                CreatePropertyAccessorResponse result = await code.CreateInterfacePropertyAccessorAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.RouteParams["propertyName"], ctx.Query("folderPath"), "Set");
                return ApiResult.Ok(result);
            });

            // --- Generic rename/move/delete for any named child under this PLC project (folders,
            // POUs, tasks, etc) - see TcPlcCodeService.cs for why this exists alongside the generic
            // /solution/tree/rename|move. {name}'s parent is located via the folderPath query param
            // (same convention as every other route here); for move, the destination is the request
            // body's destPath (relative to the PLC project root, auto-created if missing). ---

            router.Register("GET", Base + "/{plcName}/tree/{name}/xml", async ctx =>
            {
                string xml = await code.GetPlcItemXmlAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"));
                return ApiResult.Ok(new { name = ctx.RouteParams["name"], xml });
            });

            router.Register("PUT", Base + "/{plcName}/tree/{name}/rename", async ctx =>
            {
                RenameTreeItemRequest req = ctx.ReadBody<RenameTreeItemRequest>();
                RenameTreeItemResponse result = await code.RenamePlcItemAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/tree/{name}/move", async ctx =>
            {
                MoveTreeItemRequest req = ctx.ReadBody<MoveTreeItemRequest>();
                MoveTreeItemResponse result = await code.MovePlcItemAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            router.Register("DELETE", Base + "/{plcName}/tree/{name}", async ctx =>
            {
                DeletePlcItemResponse result = await code.DeletePlcItemAsync(ctx.RouteParams["plcName"], ctx.RouteParams["name"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            // --- Tasks (the PLC-side task definition itself - Priority/CycleTime) ---

            router.Register("POST", Base + "/{plcName}/tasks", async ctx =>
            {
                CreateTaskResponse result = await code.CreateTaskAsync(ctx.RouteParams["plcName"], ctx.ReadBody<CreateTaskRequest>());
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/tasks", async ctx =>
            {
                TaskListResponse result = await code.ListTasksAsync(ctx.RouteParams["plcName"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            router.Register("GET", Base + "/{plcName}/tasks/{taskName}", async ctx =>
            {
                TaskResponse result = await code.GetTaskAsync(ctx.RouteParams["plcName"], ctx.RouteParams["taskName"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            router.Register("DELETE", Base + "/{plcName}/tasks/{taskName}", async ctx =>
            {
                DeletePlcItemResponse result = await code.DeleteTaskAsync(ctx.RouteParams["plcName"], ctx.RouteParams["taskName"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            router.Register("PUT", Base + "/{plcName}/tasks/{taskName}/assignment", async ctx =>
            {
                AssignTaskRequest req = ctx.ReadBody<AssignTaskRequest>();
                AssignTaskResponse result = await code.AssignTaskAsync(ctx.RouteParams["plcName"], ctx.RouteParams["taskName"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            // --- Task program linking (links/unlinks existing Programs into an existing Task's
            // call list - does not create Task entities) ---

            router.Register("GET", Base + "/{plcName}/tasks/{taskName}/programs", async ctx =>
            {
                TaskProgramListResponse result = await code.ListTaskProgramsAsync(ctx.RouteParams["plcName"], ctx.RouteParams["taskName"], ctx.Query("folderPath"));
                return ApiResult.Ok(result);
            });

            router.Register("POST", Base + "/{plcName}/tasks/{taskName}/programs", async ctx =>
            {
                LinkProgramToTaskRequest req = ctx.ReadBody<LinkProgramToTaskRequest>();
                LinkProgramToTaskResponse result = await code.LinkProgramToTaskAsync(ctx.RouteParams["plcName"], ctx.RouteParams["taskName"], ctx.Query("folderPath"), req);
                return ApiResult.Ok(result);
            });

            router.Register("DELETE", Base + "/{plcName}/tasks/{taskName}/programs/{programName}", async ctx =>
            {
                UnlinkProgramFromTaskResponse result = await code.UnlinkProgramFromTaskAsync(ctx.RouteParams["plcName"], ctx.RouteParams["taskName"], ctx.Query("folderPath"), ctx.RouteParams["programName"]);
                return ApiResult.Ok(result);
            });
        }
    }
}
