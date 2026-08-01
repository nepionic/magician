using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using Nepionic_Magician.Api;

namespace Nepionic_Magician.Http
{
    public sealed class RouteContext
    {
        public HttpListenerContext HttpContext { get; }
        public IReadOnlyDictionary<string, string> RouteParams { get; }
        public string Body { get; }

        public RouteContext(HttpListenerContext httpContext, IReadOnlyDictionary<string, string> routeParams, string body)
        {
            HttpContext = httpContext;
            RouteParams = routeParams;
            Body = body;
        }

        public string Query(string key)
        {
            return HttpContext.Request.QueryString[key];
        }

        /// <summary>
        /// Deserializes the request body, or returns a new default-constructed T if no body was sent.
        /// </summary>
        public T ReadBody<T>() where T : new()
        {
            if (string.IsNullOrWhiteSpace(Body))
            {
                return new T();
            }

            try
            {
                T parsed = JsonHelper.Deserialize<T>(Body);
                return parsed != null ? parsed : new T();
            }
            catch (JsonException ex)
            {
                throw new ApiException("Invalid JSON request body: " + ex.Message, "INVALID_BODY");
            }
        }
    }
}
