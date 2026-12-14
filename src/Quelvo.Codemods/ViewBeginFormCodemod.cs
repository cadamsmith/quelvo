using System.Text;
using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>
/// In Razor views, gives every MVC 5 <c>Html.BeginForm</c> and <c>Html.BeginRouteForm</c> ASP.NET Core's overload with
/// <c>antiforgery: false</c>, so a POST form renders no token MVC 5 did not render.
/// </summary>
/// <remarks>
/// <para>ASP.NET Core's form helpers add an antiforgery token to every form that does not use GET, unless told not to,
/// and the token brings <c>X-Frame-Options</c> and no-cache headers with it (ADR 0130). MVC 5's never did: a view that
/// validates one renders it with <c>@Html.AntiForgeryToken()</c>, which keeps working. The five-argument
/// <c>BeginForm(action, controller, routeValues, method, htmlAttributes)</c> also has no ASP.NET Core overload and failed
/// with CS7036 without the argument.</para>
/// <para>Each MVC 5 overload maps to <c>BeginForm(action, controller, routeValues, method, false, htmlAttributes)</c> or
/// <c>BeginRouteForm(routeName, routeValues, method, false, htmlAttributes)</c>, with MVC 5's defaults (<c>null</c>,
/// <c>FormMethod.Post</c>) for what the call left out; <c>BeginForm()</c> becomes <c>BeginForm(antiforgery: false)</c>. The
/// five-argument call keeps its formatting: <c>false</c> goes in before the attributes.</para>
/// <para>Left alone: GET forms (no token either way), calls that already pass <c>antiforgery</c> or ASP.NET Core's full
/// argument list, and calls whose arguments the text cannot place: a method that is not a <c>FormMethod.X</c> member
/// where one must be, or route values that are not <c>new { ... }</c>, <c>null</c> or a <c>new RouteValueDictionary</c>.</para>
/// </remarks>
public sealed partial class ViewBeginFormCodemod : ICodemod
{
    public string Name => "view-begin-form";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
        && (file.Content.Contains("BeginForm(", StringComparison.Ordinal) || file.Content.Contains("BeginRouteForm(", StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var edits = new List<(int Start, int End, string Text)>();
        foreach (Match match in Call().Matches(content))
        {
            var open = match.Index + match.Length - 1;
            if (Arguments(content, open) is not { } spans)
            {
                continue;
            }

            var arguments = spans.Select(a => content[a.Start..a.End].Trim()).ToList();
            if (arguments.Any(a => NamedArgument().IsMatch(a)))
            {
                continue;
            }

            var route = match.Groups["route"].Success;
            if (!route && arguments.Count == 5 && IsMethod(arguments[3]))
            {
                // Keeps its formatting: "..., FormMethod.Post, false, new { ... }".
                var at = spans[4].Start;
                while (at < content.Length && content[at] == ' ')
                {
                    at++;
                }

                // Every method, GET too: the call compiles only with the argument.
                edits.Add((at, at, "false, "));

                continue;
            }

            var full = route ? RouteForm(arguments) : Form(arguments);
            if (full is null || IsGet(full[route ? 2 : 3]))
            {
                continue;
            }

            var close = spans.Count == 0 ? open + 1 : spans[^1].End;
            var text = arguments.Count == 0 && !route ? "antiforgery: false" : string.Join(", ", full);
            edits.Add((open + 1, close, text));
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var result = new StringBuilder(content);
        foreach (var (start, end, text) in edits.OrderByDescending(e => e.Start))
        {
            result.Remove(start, end - start).Insert(start, text);
        }

        return file with { Content = result.ToString() };
    }

    /// <summary>
    /// ASP.NET Core's (action, controller, routeValues, method, antiforgery, htmlAttributes) for an MVC 5 BeginForm, or
    /// null when the arguments cannot be placed.
    /// </summary>
    private static string[]? Form(List<string> a) => a.Count switch
    {
        0 => ["null", "null", "null", Post, "false", "null"],
        1 when IsRouteValues(a[0]) => ["null", "null", a[0], Post, "false", "null"],
        2 when !IsMethod(a[0]) && !IsMethod(a[1]) && !IsRouteValues(a[1]) => [a[0], a[1], "null", Post, "false", "null"],
        3 when IsMethod(a[2]) => [a[0], a[1], "null", a[2], "false", "null"],
        3 when IsRouteValues(a[2]) => [a[0], a[1], a[2], Post, "false", "null"],
        4 when IsMethod(a[3]) && IsRouteValues(a[2]) => [a[0], a[1], a[2], a[3], "false", "null"],
        4 when IsMethod(a[2]) => [a[0], a[1], "null", a[2], "false", a[3]],
        _ => null,
    };

    /// <summary>ASP.NET Core's (routeName, routeValues, method, antiforgery, htmlAttributes) for an MVC 5 BeginRouteForm.</summary>
    private static string[]? RouteForm(List<string> a) => a.Count switch
    {
        1 => [a[0], "null", Post, "false", "null"],
        2 when IsMethod(a[1]) => [a[0], "null", a[1], "false", "null"],
        2 when IsRouteValues(a[1]) => [a[0], a[1], Post, "false", "null"],
        3 when IsMethod(a[2]) && IsRouteValues(a[1]) => [a[0], a[1], a[2], "false", "null"],
        3 when IsMethod(a[1]) => [a[0], "null", a[1], "false", a[2]],
        4 when IsMethod(a[2]) && IsRouteValues(a[1]) => [a[0], a[1], a[2], "false", a[3]],
        _ => null,
    };

    private const string Post = "FormMethod.Post";

    private static bool IsMethod(string argument) => FormMethod().IsMatch(argument);

    private static bool IsGet(string argument) => argument.EndsWith("FormMethod.Get", StringComparison.Ordinal);

    private static bool IsRouteValues(string argument) =>
        argument == "null" || argument.StartsWith("new {", StringComparison.Ordinal) || argument.StartsWith("new{", StringComparison.Ordinal)
        || argument.StartsWith("new RouteValueDictionary", StringComparison.Ordinal);

    /// <summary>
    /// The arguments of the call whose <c>(</c> is at <paramref name="open"/>, as spans after each comma (or the open
    /// parenthesis), or null when the call does not close. Strings, characters and nested brackets are skipped.
    /// </summary>
    internal static List<(int Start, int End)>? Arguments(string text, int open)
    {
        var arguments = new List<(int Start, int End)>();
        var depth = 0;
        var start = open + 1;
        for (var i = open + 1; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"' or '\'':
                    var quote = text[i];
                    var verbatim = quote == '"' && i > 0 && text[i - 1] == '@';
                    for (i++; i < text.Length; i++)
                    {
                        if (verbatim && text[i] == '"' && i + 1 < text.Length && text[i + 1] == '"')
                        {
                            i++;
                        }
                        else if (!verbatim && text[i] == '\\')
                        {
                            i++;
                        }
                        else if (text[i] == quote)
                        {
                            break;
                        }
                    }

                    break;
                case '(' or '[' or '{':
                    depth++;
                    break;
                case ')' or ']' or '}' when depth > 0:
                    depth--;
                    break;
                case ')':
                    if (text[start..i].Trim().Length > 0 || arguments.Count > 0)
                    {
                        arguments.Add((start, i));
                    }

                    return arguments;
                case ',' when depth == 0:
                    arguments.Add((start, i));
                    start = i + 1;
                    break;
            }
        }

        return null;
    }

    [GeneratedRegex(@"(?<![\w])Html\.Begin(?:Form|(?<route>RouteForm))\(")]
    private static partial Regex Call();

    /// <summary>A named argument, <c>name: value</c>, which no MVC 5 call needed.</summary>
    [GeneratedRegex(@"^@?[A-Za-z_]\w*\s*:(?!:)")]
    private static partial Regex NamedArgument();

    [GeneratedRegex(@"^(?:System\.Web\.Mvc\.|Microsoft\.AspNetCore\.Mvc\.Rendering\.)?FormMethod\.\w+$")]
    private static partial Regex FormMethod();
}
