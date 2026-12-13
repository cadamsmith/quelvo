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
/// <item><c>Request.Form[k]</c> and <c>Request.Unvalidated.Form[k]</c> →
/// <c>(Context.Request.HasFormContentType ? (string)Context.Request.Form[k] : null)</c>: ASP.NET Core's <c>Form</c> throws on
/// a request that isn't form-encoded, where System.Web's was empty, and it does no request validation.
/// <c>Request.Unvalidated.QueryString[k]</c> is read like <c>QueryString[k]</c>.</item>
/// <item><c>Request[k]</c> → the query value, else the form value, read as above. System.Web also looked in the cookies and
/// the server variables; those are dropped (an assumption: views read <c>Request[k]</c> for query and form fields).
/// Only a key that is a string literal or a name, since it is read twice.</item>
/// <item><c>Request.HttpMethod</c> → <c>Context.Request.Method</c>; <c>Request.Url</c> →
/// <c>new System.Uri(UriHelper.GetEncodedUrl(Context.Request))</c>, written out in full.</item>
/// <item>A call to a method <c>HttpRequestBase</c> doesn't have, such as an app's own extension method
/// (<c>Request.IsLocalUrl(url)</c>) → <c>Context.Request.IsLocalUrl(url)</c>. An extension still declared on System.Web's
/// type fails to compile, as it did.</item>
/// </list>
/// <para><c>this.Request</c> is the page's own too. <c>Request.RequestContext.RouteData</c>, through the page or
/// <c>HttpContext.Current</c>, and <c>ViewContext.RequestContext.RouteData</c> → <c>ViewContext.RouteData</c>.</para>
/// <para>After <c>@</c> (an implicit expression) the replacement is wrapped in parentheses, so Razor reads all of it.
/// A view that declares its own <c>Request</c> is left, and so is every other member.</para>
/// </remarks>
public sealed partial class ViewRequestMembersCodemod : ICodemod
{
    private const string Query = "QueryString";

    public string Name => "view-request-members";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
        && (file.Content.Contains("Request.", StringComparison.Ordinal) || file.Content.Contains("Request[", StringComparison.Ordinal)
            || file.Content.Contains("RequestContext.RouteData", StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file) || OwnRequest().IsMatch(file.Content))
        {
            return file;
        }

        // The request's route data, through the request context: the view's own (ADR 0214).
        var content = RouteDataHop().Replace(file.Content, "ViewContext.RouteData");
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
            if (member == "Unvalidated" && Unvalidated().Match(content, end) is { Success: true, Index: var at0 } unvalidated && at0 == end)
            {
                member = unvalidated.Groups[1].Value;
                end += unvalidated.Length;
            }

            string? replacement = null;
            var plain = false;
            switch (member)
            {
                case "" or "Form":
                    if (end >= content.Length || content[end] != '[' || Bracket(content, end) is not { } formClose)
                    {
                        break;
                    }

                    var field = content[(end + 1)..(formClose - 1)];
                    if (member == "Form")
                    {
                        replacement = FormRead(field);
                    }
                    else if (SimpleKey().IsMatch(field.Trim()))
                    {
                        replacement = $"((string)Context.Request.Query[{field}] ?? {FormRead(field)})";
                    }

                    end = formClose;
                    break;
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
                case "HttpMethod":
                    replacement = "Context.Request.Method";
                    plain = true;
                    break;
                case "Url":
                    replacement = "new System.Uri(Microsoft.AspNetCore.Http.Extensions.UriHelper.GetEncodedUrl(Context.Request))";
                    break;
                case not "Unvalidated" when end < content.Length && content[end] == '(' && !RequestMethods.Contains(member):
                    replacement = $"Context.Request.{member}";
                    plain = true;
                    break;
            }

            if (replacement is null)
            {
                continue;
            }

            var implicitExpression = start > 0 && content[start - 1] == '@';
            if (implicitExpression && InCode(content, start - 1))
            {
                // A C# verbatim identifier inside code (new { ReturnUrl = @Request.Url }): the @ goes with it.
                start--;
                implicitExpression = false;
            }

            var continues = end < content.Length && content[end] is '.' or '[' or '?';
            if (!plain && (implicitExpression || continues) && !(replacement.StartsWith('(') && replacement.EndsWith(')')))
            {
                replacement = $"({replacement})";
            }

            if (!plain && implicitExpression && continues)
            {
                // @(x).Member would write ".Member" as text: the parentheses take the rest of the implicit expression.
                var tail = ImplicitTail(content, end);
                if (content[end..tail].Contains("Request", StringComparison.Ordinal))
                {
                    continue;
                }

                replacement = $"({replacement}{content[end..tail]})";
                end = tail;
            }

            edits.Add((start, end - start, replacement));
        }

        if (edits.Count == 0)
        {
            return content == file.Content ? file : file with { Content = content };
        }

        var result = new StringBuilder(content);
        foreach (var (start, length, text) in edits.OrderByDescending(e => e.Start))
        {
            result.Remove(start, length).Insert(start, text);
        }

        return file with { Content = result.ToString() };
    }

    /// <summary>System.Web's own <c>HttpRequestBase</c> methods (and <c>object</c>'s): any other call is an extension method.</summary>
    private static readonly HashSet<string> RequestMethods = new(StringComparer.Ordinal)
    {
        "Abort", "BinaryRead", "GetBufferedInputStream", "GetBufferlessInputStream", "InsertEntityBody", "MapImageCoordinates",
        "MapPath", "MapRawImageCoordinates", "SaveAs", "ValidateInput", "Equals", "GetHashCode", "GetType", "ToString",
    };

    /// <summary>A form field read as System.Web read it: null, not a throw, on a request that isn't form-encoded.</summary>
    private static string FormRead(string key) => $"(Context.Request.HasFormContentType ? (string)Context.Request.Form[{key}] : null)";

    /// <summary>
    /// Whether the <c>@</c> at <paramref name="at"/> is a C# verbatim identifier inside code: within a <c>(</c> or
    /// <c>{</c> that an earlier <c>@</c> expression on the same line opened and hasn't closed
    /// (<c>@Html.ActionLink("x", "y", new { returnUrl = @Request.RawUrl })</c>). Markup (<c>Hello, @Request...</c>,
    /// <c>(@Request...)</c>) is not: dropping an <c>@</c> there would render the code as text, where keeping one in code
    /// fails to compile.
    /// </summary>
    private static bool InCode(string content, int at)
    {
        var lineStart = content.LastIndexOf('\n', Math.Max(at - 1, 0)) + 1;
        for (var p = at - 1; p >= lineStart; p--)
        {
            if (content[p] != '@' || p > lineStart && content[p - 1] == '@' || p + 1 < content.Length && content[p + 1] == '@')
            {
                continue;
            }

            var depth = 0;
            for (var i = p + 1; i < at; i++)
            {
                switch (content[i])
                {
                    case '(' or '{':
                        depth++;
                        break;
                    case ')' or '}':
                        depth--;
                        break;
                    case '"':
                        for (i++; i < at && content[i] != '"'; i++)
                        {
                            if (content[i] == '\\')
                            {
                                i++;
                            }
                        }

                        break;
                }

                // Below zero, or back at zero with nothing chained after it: that @ expression has ended.
                if (depth < 0 || depth == 0 && content[i] is ')' or '}' && !(i + 1 < at && content[i + 1] is '.' or '(' or '['))
                {
                    depth = 0;
                    break;
                }
            }

            if (depth > 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Where the implicit expression continuing at <paramref name="from"/> ends, as Razor reads it: <c>.Name</c>,
    /// <c>[...]</c> and <c>(...)</c>, chained.
    /// </summary>
    private static int ImplicitTail(string content, int from)
    {
        var i = from;
        while (i < content.Length)
        {
            if (content[i] == '.' && i + 1 < content.Length && (char.IsLetter(content[i + 1]) || content[i + 1] == '_'))
            {
                for (i++; i < content.Length && (char.IsLetterOrDigit(content[i]) || content[i] == '_'); i++)
                {
                }
            }
            else if (content[i] is '[' or '(' && Bracket(content, i) is { } close)
            {
                i = close;
            }
            else
            {
                break;
            }
        }

        return i;
    }

    /// <summary>The position after the <c>]</c> or <c>)</c> closing the one at <paramref name="open"/>, on one line, skipping strings; null if none.</summary>
    private static int? Bracket(string content, int open)
    {
        var depth = 0;
        for (var i = open; i < content.Length && content[i] != '\n'; i++)
        {
            switch (content[i])
            {
                case '[' or '(':
                    depth++;
                    break;
                case ']' or ')' when --depth == 0:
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

    /// <summary>
    /// The page's own <c>Request</c> (bare or <c>this.Request</c>), not a member of something else nor part of a longer
    /// name, then a member or an indexer (an empty <c>member</c>).
    /// </summary>
    [GeneratedRegex(@"(?<![\w.])(?:this\.)?Request(?:\.(?<member>\w+)|(?<member>)(?=\[))(?![\w])")]
    private static partial Regex Member();

    /// <summary><c>Request.RequestContext.RouteData</c>, from <c>HttpContext.Current</c> or the page, or <c>ViewContext.RequestContext.RouteData</c>.</summary>
    [GeneratedRegex(@"(?<![\w.])(?:this\.)?(?:(?:HttpContext\.Current\.)?Request|ViewContext)\.RequestContext\.RouteData(?!\w)")]
    private static partial Regex RouteDataHop();

    [GeneratedRegex(@"\G\.(Form|QueryString)(?=\[)")]
    private static partial Regex Unvalidated();

    /// <summary>A key safe to read twice: a string literal or a name.</summary>
    [GeneratedRegex(@"^(""[^""\\]*""|[A-Za-z_]\w*(\.\w+)*)$")]
    private static partial Regex SimpleKey();

    [GeneratedRegex(@"\G\.Value(?![\w(])")]
    private static partial Regex CookieValue();

    [GeneratedRegex(@"\G\s*[!=]=\s*null(?![\w.])")]
    private static partial Regex NullCheck();

    /// <summary>A view that declares a <c>Request</c> of its own (a local, an injection, a property).</summary>
    [GeneratedRegex(@"(@inject\s+\S+\s+Request\b)|(\b(var|string|object|dynamic|[A-Z]\w*)\s+Request\s*[=;{])")]
    private static partial Regex OwnRequest();
}
