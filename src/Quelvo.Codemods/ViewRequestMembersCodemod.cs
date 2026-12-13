using System.Text;
using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>
/// In Razor views, moves the page's own <c>Request</c> (MVC 5's <c>WebViewPage.Request</c>, gone on ASP.NET Core) to
/// <c>Context.Request</c> for the members with an exact match (ADR 0106).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>Request.QueryString[k]</c> → <c>(string)Context.Request.Query[k]</c>: null when missing and comma-joined when
/// repeated, like <c>NameValueCollection</c> (ADR 0097).</item>
/// <item><c>Request.RawUrl</c> → <c>UriHelper.GetEncodedPathAndQuery(Context.Request)</c>, written out in full.</item>
/// <item><c>Request.IsAuthenticated</c> → <c>(User.Identity?.IsAuthenticated == true)</c>.</item>
/// <item><c>Request.Path</c> → <c>(Context.Request.PathBase + Context.Request.Path).Value</c>: System.Web's path
/// included the application's own.</item>
/// <item><c>Request.Cookies[k].Value</c>, and <c>Request.Cookies[k]</c> compared with <c>null</c> →
/// <c>Context.Request.Cookies[k]</c>, which is the value.</item>
/// </list>
/// <para>After <c>@</c> (an implicit expression) the replacement is wrapped in parentheses, so Razor reads all of it.
/// A view that declares its own <c>Request</c> is left, and so is every other member.</para>
/// </remarks>
public sealed partial class ViewRequestMembersCodemod : ICodemod
{
    private const string Query = "QueryString";

    public string Name => "view-request-members";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) && file.Content.Contains("Request.", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file) || OwnRequest().IsMatch(file.Content))
        {
            return file;
        }

        var content = file.Content;
        var edits = new List<(int Start, int Length, string Text)>();
        foreach (Match match in Member().Matches(content))
        {
            var start = match.Index;
            var end = match.Index + match.Length;
            if (start > 1 && content[start - 1] == '@' && content[start - 2] == '@')
            {
                continue; // @@ writes an @: what follows is text.
            }

            var member = match.Groups["member"].Value;
            string? replacement = null;
            switch (member)
            {
                case Query or "Cookies":
                    if (end >= content.Length || content[end] != '[' || Bracket(content, end) is not { } close)
                    {
                        break;
                    }

                    var key = content[(end + 1)..(close - 1)];
                    if (member == Query)
                    {
                        replacement = $"(string)Context.Request.Query[{key}]";
                        end = close;
                        break;
                    }

                    // HttpCookie → its value: through .Value, or a null check, nothing else.
                    if (CookieValue().Match(content, close) is { Success: true, Index: var at } value && at == close)
                    {
                        replacement = $"Context.Request.Cookies[{key}]";
                        end = close + value.Length;
                    }
                    else if (NullCheck().Match(content, close) is { Success: true, Index: var check } && check == close)
                    {
                        replacement = $"Context.Request.Cookies[{key}]";
                        end = close;
                    }

                    break;
                case "RawUrl":
                    replacement = "Microsoft.AspNetCore.Http.Extensions.UriHelper.GetEncodedPathAndQuery(Context.Request)";
                    break;
                case "IsAuthenticated":
                    replacement = "(User.Identity?.IsAuthenticated == true)";
                    break;
                case "Path":
                    replacement = "(Context.Request.PathBase + Context.Request.Path).Value";
                    break;
            }

            if (replacement is null)
            {
                continue;
            }

            var implicitExpression = start > 0 && content[start - 1] == '@';
            var continues = end < content.Length && content[end] is '.' or '[' or '?';
            if ((implicitExpression || continues) && !(replacement.StartsWith('(') && replacement.EndsWith(')')))
            {
                replacement = $"({replacement})";
            }

            edits.Add((start, end - start, replacement));
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var result = new StringBuilder(content);
        foreach (var (start, length, text) in edits.OrderByDescending(e => e.Start))
        {
            result.Remove(start, length).Insert(start, text);
        }

        return file with { Content = result.ToString() };
    }

    /// <summary>The position after the <c>]</c> closing the <c>[</c> at <paramref name="open"/>, on one line, skipping strings; null if none.</summary>
    private static int? Bracket(string content, int open)
    {
        var depth = 0;
        for (var i = open; i < content.Length && content[i] != '\n'; i++)
        {
            switch (content[i])
            {
                case '[':
                    depth++;
                    break;
                case ']' when --depth == 0:
                    return i + 1;
                case '"':
                    for (i++; i < content.Length && content[i] != '"' && content[i] != '\n'; i++)
                    {
                        if (content[i] == '\\')
                        {
                            i++;
                        }
                    }

                    break;
            }
        }

        return null;
    }

    /// <summary>The page's own <c>Request</c>: not a member of something else, not part of a longer name.</summary>
    [GeneratedRegex(@"(?<![\w.])Request\.(?<member>QueryString|Cookies|RawUrl|IsAuthenticated|Path)(?![\w])")]
    private static partial Regex Member();

    [GeneratedRegex(@"\G\.Value(?![\w(])")]
    private static partial Regex CookieValue();

    [GeneratedRegex(@"\G\s*[!=]=\s*null(?![\w.])")]
    private static partial Regex NullCheck();

    /// <summary>A view that declares a <c>Request</c> of its own (a local, an injection, a property).</summary>
    [GeneratedRegex(@"(@inject\s+\S+\s+Request\b)|(\b(var|string|object|dynamic|[A-Z]\w*)\s+Request\s*[=;{])")]
    private static partial Regex OwnRequest();
}
