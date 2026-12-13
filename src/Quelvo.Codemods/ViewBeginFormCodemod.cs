using System.Text;
using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>
/// In Razor views, gives MVC 5's <c>Html.BeginForm(action, controller, routeValues, method, htmlAttributes)</c> the
/// <c>antiforgery</c> argument ASP.NET Core's five-value overload takes before the attributes:
/// <c>Html.BeginForm(action, controller, routeValues, method, false, htmlAttributes)</c>.
/// </summary>
/// <remarks>
/// <para>ASP.NET Core has no overload with those five arguments; the call binds to
/// <c>IHtmlHelper.BeginForm(actionName, controllerName, routeValues, method, antiforgery, htmlAttributes)</c> and fails with
/// CS7036. <c>false</c> writes no antiforgery token, as MVC 5 did: a view that validates one renders it with
/// <c>@Html.AntiForgeryToken()</c>, as before.</para>
/// <para>Only a call with exactly five arguments whose fourth is a <c>FormMethod.X</c> member. Others are left.</para>
/// </remarks>
public sealed partial class ViewBeginFormCodemod : ICodemod
{
    public string Name => "view-begin-form";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) && file.Content.Contains("BeginForm(", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var inserts = new List<int>();
        foreach (Match match in Call().Matches(content))
        {
            var open = match.Index + match.Length - 1;
            if (Arguments(content, open) is [_, _, _, var method, var attributes] && FormMethod().IsMatch(content[method.Start..method.End].Trim()))
            {
                inserts.Add(attributes.Start);
            }
        }

        if (inserts.Count == 0)
        {
            return file;
        }

        var result = new StringBuilder(content);
        foreach (var at in inserts.OrderDescending())
        {
            // The attributes' leading space stays with them: "..., FormMethod.Post, false, new { ... }".
            var spaces = 0;
            while (at + spaces < content.Length && content[at + spaces] == ' ')
            {
                spaces++;
            }

            result.Insert(at + spaces, "false, ");
        }

        return file with { Content = result.ToString() };
    }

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

    [GeneratedRegex(@"(?<![\w])Html\.BeginForm\(")]
    private static partial Regex Call();

    [GeneratedRegex(@"^(?:System\.Web\.Mvc\.|Microsoft\.AspNetCore\.Mvc\.Rendering\.)?FormMethod\.\w+$")]
    private static partial Regex FormMethod();
}
