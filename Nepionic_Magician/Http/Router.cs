using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Nepionic_Magician.Http
{
    /// <summary>
    /// Documentation for one route - what GET /api/v1/routes and /api/v1/openapi.json are built
    /// from. The request/response types are the DTO classes the handler actually reads and returns.
    /// </summary>
    public sealed class RouteDoc
    {
        public string Summary { get; set; }
        public System.Type Request { get; set; }
        public System.Type Response { get; set; }
        public string[] Query { get; set; }
    }

    /// <summary>A registered route as reported by Router.Routes.</summary>
    public sealed class RouteInfo
    {
        public string Method { get; set; }
        public string Path { get; set; }
        public IReadOnlyList<string> PathParams { get; set; }
        public RouteDoc Doc { get; set; }
    }

    public sealed class MatchedRoute
    {
        public RouteHandler Handler { get; }
        public IReadOnlyDictionary<string, string> Params { get; }

        public MatchedRoute(RouteHandler handler, IReadOnlyDictionary<string, string> routeParams)
        {
            Handler = handler;
            Params = routeParams;
        }
    }

    /// <summary>
    /// Dictionary-style method+path router. Supports {name} segments for future routes;
    /// current MVP routes are all static paths (dotted symbol paths go in the query string instead).
    /// </summary>
    public sealed class Router
    {
        private sealed class Route
        {
            public string Method;
            public Regex Pattern;
            public string Path;
            public List<string> ParamNames;
            public RouteHandler Handler;
            public RouteDoc Doc;
        }

        private readonly List<Route> _routes = new List<Route>();

        /// <summary>Every registered route, in registration order.</summary>
        public IReadOnlyList<RouteInfo> Routes
        {
            get
            {
                var result = new List<RouteInfo>();
                foreach (Route route in _routes)
                {
                    result.Add(new RouteInfo { Method = route.Method, Path = route.Path, PathParams = route.ParamNames, Doc = route.Doc });
                }

                return result;
            }
        }

        public void Register(string method, string path, RouteHandler handler, RouteDoc doc = null)
        {
            var paramNames = new List<string>();
            string patternStr = "^" + Regex.Replace(path, "{([a-zA-Z0-9_]+)}", m =>
            {
                paramNames.Add(m.Groups[1].Value);
                return "(?<" + m.Groups[1].Value + ">[^/]+)";
            }) + "$";

            _routes.Add(new Route
            {
                Method = method.ToUpperInvariant(),
                Path = path,
                Pattern = new Regex(patternStr, RegexOptions.Compiled),
                ParamNames = paramNames,
                Handler = handler,
                Doc = doc
            });
        }

        public MatchedRoute Match(string method, string path)
        {
            foreach (var route in _routes)
            {
                if (!string.Equals(route.Method, method, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                System.Text.RegularExpressions.Match m = route.Pattern.Match(path);
                if (!m.Success)
                {
                    continue;
                }

                var routeParams = new Dictionary<string, string>();
                foreach (string name in route.ParamNames)
                {
                    routeParams[name] = m.Groups[name].Value;
                }

                return new MatchedRoute(route.Handler, routeParams);
            }

            return null;
        }
    }
}
