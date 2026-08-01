using System.Text.Json;
using System.Text.Json.Serialization;
using Nepionic_Magician.Api;

namespace Nepionic_Magician.Http
{
    internal static class JsonHelper
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false
        };

        public static string Serialize(ApiResult result)
        {
            return JsonSerializer.Serialize(result, Options);
        }

        public static T Deserialize<T>(string json)
        {
            return JsonSerializer.Deserialize<T>(json, Options);
        }
    }
}
