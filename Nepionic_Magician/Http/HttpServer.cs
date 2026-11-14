using System;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nepionic_Magician.Api;

namespace Nepionic_Magician.Http
{
    /// <summary>
    /// Loopback-only HTTP host. Accepts on a dedicated background thread and dispatches each
    /// request to the thread pool so a single slow request never blocks new connections; the VS
    /// UI thread is never touched here - route handlers hop to it themselves when they need to.
    /// </summary>
    internal sealed class HttpServer
    {
        private readonly Router _router;
        private HttpListener _listener;
        private Thread _acceptThread;
        private volatile bool _stopping;

        public HttpServer(Router router)
        {
            _router = router;
        }

        public bool IsRunning => _listener != null && _listener.IsListening;

        /// <summary>Optional sink for a one-line summary of each handled request. Invoked off the
        /// accept/request thread pool - must be safe to call from any thread.</summary>
        public Action<string> RequestLogger { get; set; }

        /// <summary>The port actually bound, once Start() succeeds - may differ from the preferred
        /// port passed to Start() if it was taken (e.g. by another running VS instance).</summary>
        public int Port { get; private set; }

        /// <summary>
        /// Tries <paramref name="preferredPort"/> first, then increments up to
        /// <paramref name="maxAttempts"/> times so multiple VS instances each hosting this extension
        /// don't collide on the same fixed port.
        /// </summary>
        public void Start(int preferredPort, int maxAttempts = 20)
        {
            HttpListenerException lastException = null;

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                int candidatePort = preferredPort + attempt;
                var listener = new HttpListener();
                listener.Prefixes.Add($"http://127.0.0.1:{candidatePort}/");

                try
                {
                    listener.Start();
                }
                catch (HttpListenerException ex)
                {
                    lastException = ex;
                    listener.Close();
                    continue;
                }

                _listener = listener;
                Port = candidatePort;
                _stopping = false;

                _acceptThread = new Thread(AcceptLoop)
                {
                    IsBackground = true,
                    Name = "NepionicMagician-HttpAccept"
                };
                _acceptThread.Start();
                return;
            }

            throw new InvalidOperationException(
                $"Could not bind an HTTP listener to any port in [{preferredPort}, {preferredPort + maxAttempts - 1}].",
                lastException);
        }

        public void Stop()
        {
            _stopping = true;
            try
            {
                _listener?.Stop();
            }
            catch (ObjectDisposedException)
            {
            }

            _acceptThread?.Join(TimeSpan.FromSeconds(3));

            try
            {
                _listener?.Close();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private void AcceptLoop()
        {
            while (!_stopping)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = _listener.GetContext();
                }
                catch (HttpListenerException)
                {
                    break; // listener was stopped
                }
                catch (ObjectDisposedException)
                {
                    break;
                }

                HttpListenerContext capturedCtx = ctx;
                ThreadPool.QueueUserWorkItem(_ => HandleRequest(capturedCtx));
            }
        }

        private async void HandleRequest(HttpListenerContext ctx)
        {
            string method = ctx.Request.HttpMethod;
            string path = ctx.Request.Url.AbsolutePath + ctx.Request.Url.Query;
            ApiResult result;
            int statusCode;
            RouteContext routeContext = null;

            try
            {
                // The listener is bound to 127.0.0.1 only, so nothing off-machine can connect - but a web
                // page in a local browser can still fire requests at http://127.0.0.1:<port>/ (it can't
                // read the response, yet the request runs: /ide/close, activation, downloads...). Browsers
                // mark such requests: Origin on every cross-site POST/PUT/DELETE, and Sec-Fetch-Site on
                // every request in modern browsers ("none" = the user typed the URL). Scripts, curl,
                // PowerShell and other local tools send neither, so refuse anything that looks browser-made.
                string origin = ctx.Request.Headers["Origin"];
                string fetchSite = ctx.Request.Headers["Sec-Fetch-Site"];
                if (!string.IsNullOrEmpty(origin)
                    || (!string.IsNullOrEmpty(fetchSite) && !string.Equals(fetchSite, "none", StringComparison.OrdinalIgnoreCase)))
                {
                    statusCode = 403;
                    WriteResponse(ctx, statusCode, ApiResult.Fail(
                        "Requests from web pages are not accepted (Origin / Sec-Fetch-Site header present).",
                        "BROWSER_REQUEST_REJECTED"));
                    LogRequest(method, path, statusCode);
                    return;
                }

                MatchedRoute route = _router.Match(ctx.Request.HttpMethod, ctx.Request.Url.AbsolutePath);
                if (route == null)
                {
                    statusCode = 404;
                    WriteResponse(ctx, statusCode, ApiResult.Fail("No route for " + method + " " + ctx.Request.Url.AbsolutePath, "ROUTE_NOT_FOUND"));
                    LogRequest(method, path, statusCode);
                    return;
                }

                string body = await ReadBodyAsync(ctx.Request).ConfigureAwait(false);

                // A body must be JSON and say so: a browser "simple" request (no CORS preflight) can only
                // send text/plain, form-urlencoded or multipart bodies, so this closes that route too.
                if (!string.IsNullOrWhiteSpace(body)
                    && (ctx.Request.ContentType == null
                        || !ctx.Request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)))
                {
                    statusCode = 415;
                    WriteResponse(ctx, statusCode, ApiResult.Fail(
                        "Request bodies must be sent with Content-Type: application/json.",
                        "UNSUPPORTED_CONTENT_TYPE"));
                    LogRequest(method, path, statusCode);
                    return;
                }

                routeContext = new RouteContext(ctx, route.Params, body);
                result = await route.Handler(routeContext).ConfigureAwait(false);
                statusCode = result.Success ? 200 : 502;
            }
            catch (ApiException aex)
            {
                result = ApiResult.Fail(aex.Message, aex.Code, aex.Details);
                statusCode = 502;
            }
            catch (Exception ex)
            {
                result = ApiResult.Fail(ex.Message, "INTERNAL_ERROR");
                statusCode = 500;
            }

            // A handler may have already written its own raw response (e.g. WriteRawText for a
            // plain-text view) - don't double-write the JSON envelope on top of it.
            if (routeContext == null || !routeContext.ResponseHandled)
            {
                WriteResponse(ctx, statusCode, result);
            }

            LogRequest(method, path, statusCode);
        }

        private void LogRequest(string method, string path, int statusCode)
        {
            try
            {
                RequestLogger?.Invoke($"{method} {path} -> {statusCode}");
            }
            catch
            {
                // logging must never take down request handling
            }
        }

        private static async Task<string> ReadBodyAsync(HttpListenerRequest request)
        {
            if (!request.HasEntityBody)
            {
                return null;
            }

            using (var reader = new StreamReader(request.InputStream, request.ContentEncoding ?? Encoding.UTF8))
            {
                return await reader.ReadToEndAsync().ConfigureAwait(false);
            }
        }

        private static void WriteResponse(HttpListenerContext ctx, int statusCode, ApiResult result)
        {
            try
            {
                string json = JsonHelper.Serialize(result);
                byte[] buffer = Encoding.UTF8.GetBytes(json);
                ctx.Response.StatusCode = statusCode;
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.ContentLength64 = buffer.Length;
                ctx.Response.OutputStream.Write(buffer, 0, buffer.Length);
            }
            catch (HttpListenerException)
            {
                // client disconnected before the response could be written; nothing to do
            }
            catch (InvalidOperationException)
            {
            }
            finally
            {
                try
                {
                    ctx.Response.OutputStream.Close();
                }
                catch (Exception)
                {
                }
            }
        }
    }
}
