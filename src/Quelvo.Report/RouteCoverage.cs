using Quelvo.Core;
using Quelvo.Replay;

namespace Quelvo.Report;

/// <summary>An action, and how many replayed requests reached it.</summary>
public sealed record ActionCoverage(ActionInfo Action, int Requests);

/// <summary>
/// Which actions the replayed requests reached (ADR 0067). A request is matched to an action by the attribute routes
/// found in the source, then by the conventional MVC route <c>{controller}/{action}/{id?}</c> (a bare <c>/</c> is
/// <c>Home/Index</c>) and the conventional Web API route <c>api/{controller}/{id?}</c>. Routes registered in code are not
/// read, so a request they serve counts as unmatched, and the report says so.
/// </summary>
public sealed class RouteCoverage
{
    private RouteCoverage(IReadOnlyList<ActionCoverage> actions, IReadOnlyList<ReplayedExchange> unmatched, int matched)
    {
        Actions = actions;
        Unmatched = unmatched;
        MatchedRequests = matched;
    }

    public IReadOnlyList<ActionCoverage> Actions { get; }

    public IReadOnlyList<ReplayedExchange> Unmatched { get; }

    public int MatchedRequests { get; }

    public static RouteCoverage Compute(IReadOnlyList<ActionInfo> actions, IReadOnlyList<ReplayedExchange> exchanges)
    {
        var counts = new int[actions.Count];
        var unmatched = new List<ReplayedExchange>();
        var matched = 0;
        foreach (var exchange in exchanges)
        {
            var index = Match(actions, exchange.Method, exchange.PathAndQuery);
            if (index < 0)
            {
                unmatched.Add(exchange);
                continue;
            }

            counts[index]++;
            matched++;
        }

        return new RouteCoverage([.. actions.Select((a, i) => new ActionCoverage(a, counts[i]))], unmatched, matched);
    }

    /// <summary>Index of the action that serves the request, or -1.</summary>
    public static int Match(IReadOnlyList<ActionInfo> actions, string method, string pathAndQuery)
    {
        var path = pathAndQuery;
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0)
        {
            path = path[..cut];
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);

        bool VerbOk(ActionInfo a) =>
            a.Verbs.Count == 0 || a.Verbs.Contains(method, StringComparer.OrdinalIgnoreCase);

        // Attribute routes first: they replace the conventional route for their action.
        for (var i = 0; i < actions.Count; i++)
        {
            if (actions[i].Route is { } route && VerbOk(actions[i]) && TemplateMatches(route, segments))
            {
                return i;
            }
        }

        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            if (a.Route is not null || !VerbOk(a))
            {
                continue;
            }

            if (a.IsApi)
            {
                // api/{controller}/{id?}: the verb picks the action, so one that names no verb is not reachable.
                if (a.Verbs.Count > 0 && segments.Length is 2 or 3
                    && segments[0].Equals("api", StringComparison.OrdinalIgnoreCase)
                    && segments[1].Equals(a.Controller, StringComparison.OrdinalIgnoreCase)
                   )
                {
                    return i;
                }

                continue;
            }

            var controller = segments.Length > 0 ? segments[0] : "Home";
            var action = segments.Length > 1 ? segments[1] : "Index";
            if (segments.Length <= 3
                && controller.Equals(a.Controller, StringComparison.OrdinalIgnoreCase)
                && action.Equals(a.Action, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool TemplateMatches(string template, string[] segments)
    {
        var parts = template.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var required = parts.Count(p => !IsOptional(p));
        if (segments.Length < required || segments.Length > parts.Length)
        {
            return false;
        }

        for (var i = 0; i < segments.Length; i++)
        {
            if (!(parts[i].StartsWith('{') || parts[i].Equals(segments[i], StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsOptional(string part) =>
        part.StartsWith('{') && (part.Contains('?', StringComparison.Ordinal) || part.Contains('=', StringComparison.Ordinal));
}
