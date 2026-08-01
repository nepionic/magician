using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Nepionic_Magician.Http
{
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
            public List<string> ParamNames;
            public RouteHandler Handler;
        }

        private readonly List<Route> _routes = new List<Route>();

        public void Register(string method, string path, RouteHandler handler)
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
                Pattern = new Regex(patternStr, RegexOptions.Compiled),
                ParamNames = paramNames,
                Handler = handler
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
