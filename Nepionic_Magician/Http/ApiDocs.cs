using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Nepionic_Magician.Api;
using Nepionic_Magician.Options;

namespace Nepionic_Magician.Http
{
    /// <summary>
    /// Machine-readable description of the API, generated from the router's own registrations
    /// (RouteDoc on each Register call) and the DTO classes by reflection - so it can't drift from
    /// the code. GET /api/v1/routes is a compact list; GET /api/v1/openapi.json is OpenAPI 3.0.3.
    /// </summary>
    internal static class ApiDocs
    {
        public static void Register(Router router)
        {
            router.Register("GET", ServerOptions.ApiPrefix + "/routes", ctx =>
            {
                return Task.FromResult(ApiResult.Ok(BuildRouteList(router)));
            }, new RouteDoc { Summary = "Compact list of every route: method, path, summary, path/query parameters, request/response type names." });

            router.Register("GET", ServerOptions.ApiPrefix + "/openapi.json", ctx =>
            {
                string json = JsonSerializer.Serialize(BuildOpenApi(router, ctx.HttpContext.Request.Url.Port), new JsonSerializerOptions { WriteIndented = false });
                ctx.WriteRawText(json, "application/json; charset=utf-8");
                return Task.FromResult(ApiResult.Ok());
            }, new RouteDoc { Summary = "OpenAPI 3.0.3 document for this API (returned raw, not in the {success, data} envelope)." });
        }

        private static object BuildRouteList(Router router)
        {
            var routes = router.Routes.Select(r => new Dictionary<string, object>
            {
                ["method"] = r.Method,
                ["path"] = r.Path,
                ["summary"] = r.Doc?.Summary,
                ["pathParams"] = r.PathParams,
                ["query"] = r.Doc?.Query ?? new string[0],
                ["request"] = r.Doc?.Request?.Name,
                ["response"] = r.Doc?.Response?.Name
            }.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value)).ToList();

            return new Dictionary<string, object>
            {
                ["count"] = routes.Count,
                ["envelope"] = "Every response is {success, data, error:{message, code}}; 'response' is the type of data.",
                ["routes"] = routes
            };
        }

        private static Dictionary<string, object> BuildOpenApi(Router router, int port)
        {
            var schemas = new SortedDictionary<string, object>(StringComparer.Ordinal);
            schemas["ApiError"] = new Dictionary<string, object>
            {
                ["type"] = "object",
                ["properties"] = new Dictionary<string, object>
                {
                    ["message"] = new Dictionary<string, object> { ["type"] = "string" },
                    ["code"] = new Dictionary<string, object> { ["type"] = "string", ["description"] = "Stable error code, e.g. PLC_LOGGED_IN, BUILD_FAILED" }
                }
            };

            var paths = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (RouteInfo route in router.Routes)
            {
                if (!paths.TryGetValue(route.Path, out object entry))
                {
                    entry = new Dictionary<string, object>();
                    paths[route.Path] = entry;
                }

                var parameters = new List<object>();
                foreach (string name in route.PathParams)
                {
                    parameters.Add(new Dictionary<string, object>
                    {
                        ["name"] = name, ["in"] = "path", ["required"] = true,
                        ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                    });
                }

                foreach (string name in route.Doc?.Query ?? new string[0])
                {
                    parameters.Add(new Dictionary<string, object>
                    {
                        ["name"] = name, ["in"] = "query", ["required"] = false,
                        ["schema"] = new Dictionary<string, object> { ["type"] = "string" }
                    });
                }

                object dataSchema = route.Doc?.Response != null ? SchemaFor(route.Doc.Response, schemas) : new Dictionary<string, object>();
                var operation = new Dictionary<string, object>
                {
                    ["operationId"] = OperationId(route),
                    ["responses"] = new Dictionary<string, object>
                    {
                        ["200"] = Envelope("Success", dataSchema, true),
                        ["default"] = Envelope("Failure (4xx/5xx): success=false, error set", new Dictionary<string, object>(), false)
                    }
                };

                if (!string.IsNullOrEmpty(route.Doc?.Summary))
                {
                    operation["summary"] = route.Doc.Summary;
                }

                if (parameters.Count > 0)
                {
                    operation["parameters"] = parameters;
                }

                if (route.Doc?.Request != null)
                {
                    operation["requestBody"] = new Dictionary<string, object>
                    {
                        ["required"] = false,
                        ["content"] = new Dictionary<string, object>
                        {
                            ["application/json"] = new Dictionary<string, object> { ["schema"] = SchemaFor(route.Doc.Request, schemas) }
                        }
                    };
                }

                ((Dictionary<string, object>)entry)[route.Method.ToLowerInvariant()] = operation;
            }

            return new Dictionary<string, object>
            {
                ["openapi"] = "3.0.3",
                ["info"] = new Dictionary<string, object>
                {
                    ["title"] = "Nepionic_Magician",
                    ["version"] = BuildVersion(),
                    ["description"] = "REST API inside TwinCAT XAE (TcXaeShell / Visual Studio) driving the TwinCAT Automation Interface and ADS. " +
                        "Loopback only. Requests carrying Origin or Sec-Fetch-Site (other than none) are refused; request bodies must be application/json."
                },
                ["servers"] = new[] { new Dictionary<string, object> { ["url"] = "http://127.0.0.1:" + port } },
                ["paths"] = paths,
                ["components"] = new Dictionary<string, object> { ["schemas"] = schemas }
            };
        }

        private static object Envelope(string description, object dataSchema, bool success)
        {
            var properties = new Dictionary<string, object>
            {
                ["success"] = new Dictionary<string, object> { ["type"] = "boolean", ["enum"] = new[] { success } },
                ["data"] = dataSchema,
                ["error"] = new Dictionary<string, object> { ["$ref"] = "#/components/schemas/ApiError" }
            };

            return new Dictionary<string, object>
            {
                ["description"] = description,
                ["content"] = new Dictionary<string, object>
                {
                    ["application/json"] = new Dictionary<string, object>
                    {
                        ["schema"] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = properties }
                    }
                }
            };
        }

        private static string OperationId(RouteInfo route)
        {
            string path = route.Path.StartsWith(ServerOptions.ApiPrefix) ? route.Path.Substring(ServerOptions.ApiPrefix.Length) : route.Path;
            var parts = path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim('{', '}'))
                .Select(p => string.Concat(p.Split('-', '.').Select(w => w.Length == 0 ? w : char.ToUpperInvariant(w[0]) + w.Substring(1))));
            return route.Method.ToLowerInvariant() + string.Concat(parts);
        }

        private static object SchemaFor(Type type, SortedDictionary<string, object> schemas)
        {
            Type underlying = Nullable.GetUnderlyingType(type);
            if (underlying != null)
            {
                return SchemaFor(underlying, schemas);
            }

            if (type == typeof(string) || type == typeof(char)) return Simple("string");
            if (type == typeof(bool)) return Simple("boolean");
            if (type == typeof(int) || type == typeof(short) || type == typeof(byte) || type == typeof(sbyte) || type == typeof(ushort)) return Simple("integer", "int32");
            if (type == typeof(long) || type == typeof(uint) || type == typeof(ulong)) return Simple("integer", "int64");
            if (type == typeof(float) || type == typeof(double) || type == typeof(decimal)) return Simple("number");
            if (type == typeof(DateTime) || type == typeof(DateTimeOffset)) return Simple("string", "date-time");
            if (type == typeof(Guid)) return Simple("string", "uuid");
            if (type.IsEnum) return Simple("integer");
            if (type == typeof(object) || type == typeof(JsonElement)) return new Dictionary<string, object>();

            Type dictionary = type.GetInterfaces().Concat(new[] { type })
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));
            if (dictionary != null)
            {
                return new Dictionary<string, object> { ["type"] = "object", ["additionalProperties"] = SchemaFor(dictionary.GetGenericArguments()[1], schemas) };
            }

            if (type.IsArray)
            {
                return new Dictionary<string, object> { ["type"] = "array", ["items"] = SchemaFor(type.GetElementType(), schemas) };
            }

            Type enumerable = type.GetInterfaces().Concat(new[] { type })
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            if (enumerable != null)
            {
                return new Dictionary<string, object> { ["type"] = "array", ["items"] = SchemaFor(enumerable.GetGenericArguments()[0], schemas) };
            }

            if (typeof(IEnumerable).IsAssignableFrom(type))
            {
                return new Dictionary<string, object> { ["type"] = "array", ["items"] = new Dictionary<string, object>() };
            }

            string name = type.Name;
            if (!schemas.ContainsKey(name))
            {
                var properties = new SortedDictionary<string, object>(StringComparer.Ordinal);
                schemas[name] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = properties };
                foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (property.GetIndexParameters().Length > 0 || property.GetCustomAttribute<JsonIgnoreAttribute>() != null)
                    {
                        continue;
                    }

                    string jsonName = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                        ?? JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                    properties[jsonName] = SchemaFor(property.PropertyType, schemas);
                }
            }

            return new Dictionary<string, object> { ["$ref"] = "#/components/schemas/" + name };
        }

        private static Dictionary<string, object> Simple(string type, string format = null)
        {
            var schema = new Dictionary<string, object> { ["type"] = type };
            if (format != null)
            {
                schema["format"] = format;
            }

            return schema;
        }

        private static string BuildVersion()
        {
            Assembly assembly = typeof(ApiDocs).Assembly;
            string commit = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GitCommit")?.Value;
            string version = assembly.GetName().Version?.ToString() ?? "0";
            return string.IsNullOrEmpty(commit) ? version : version + "+" + commit;
        }
    }
}
