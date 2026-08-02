using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.Json;
using Nepionic_Magician.Api;

namespace Nepionic_Magician.Http
{
    public sealed class RouteContext
    {
        public HttpListenerContext HttpContext { get; }
        public IReadOnlyDictionary<string, string> RouteParams { get; }
        public string Body { get; }

        /// <summary>Set by WriteRawText - tells HttpServer.HandleRequest the response was already
        /// written directly (e.g. plain text, not the standard JSON envelope) and it should skip its
        /// own WriteResponse call.</summary>
        public bool ResponseHandled { get; private set; }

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
        /// Writes a raw text response directly (real newlines, not JSON-escaped), bypassing the
        /// standard {success,data} envelope entirely - for routes where a caller wants to view/copy
        /// plain output (e.g. ?format=text on a source-view endpoint) rather than parse JSON.
        /// </summary>
        public void WriteRawText(string text, string contentType = "text/plain; charset=utf-8")
        {
            byte[] buffer = Encoding.UTF8.GetBytes(text ?? "");
            HttpContext.Response.StatusCode = 200;
            HttpContext.Response.ContentType = contentType;
            HttpContext.Response.ContentLength64 = buffer.Length;
            HttpContext.Response.OutputStream.Write(buffer, 0, buffer.Length);
            HttpContext.Response.OutputStream.Close();
            ResponseHandled = true;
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
