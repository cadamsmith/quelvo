using System.Text;
using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>
/// Turns a view's MVC 5 <c>@helper</c> into a local function with markup (ADR 0160). ASP.NET Core's Razor has no
/// <c>@helper</c> (RZ1002, "The helper directive is not supported").
/// </summary>
/// <remarks>
/// <para><c>@helper Name(params) { body }</c> becomes</para>
/// <code>
/// @{
///     Microsoft.AspNetCore.Html.IHtmlContent Name(params)
/// { body
///         return Microsoft.AspNetCore.Html.HtmlString.Empty;
///     }
/// }
/// </code>
/// <para>The body's markup is written when the function runs, and it returns empty content. So every call site keeps
/// its <c>@Name(args)</c>, whether it is in markup or in a code block, and its output lands where the helper's did. That
/// was checked at run time on .NET 10, with calls in code and inline in markup. A local function that returns
/// <c>void</c> would need <c>@{ Name(args); }</c> in markup and <c>Name(args);</c> in code, which means telling the two
/// apart, and a wrong guess prints the call as text.</para>
/// <para>Left alone: helpers under <c>App_Code</c> (global, called from other views as <c>@File.Name()</c>), a helper
/// whose body has a <c>return</c>, and one whose braces don't balance outside quoted strings.</para>
/// </remarks>
public sealed partial class RazorHelperLocalFunctionCodemod : ICodemod
{
    private const string Content = "Microsoft.AspNetCore.Html.IHtmlContent";
    private const string Empty = "Microsoft.AspNetCore.Html.HtmlString.Empty";

    public string Name => "razor-helper-local-function";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
        && !file.Path.Replace('\\', '/').Split('/').Contains("App_Code", StringComparer.OrdinalIgnoreCase)
        && HelperLine().IsMatch(file.Content);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var builder = new StringBuilder(content.Length + 256);
        var at = 0;
        foreach (Match helper in HelperLine().Matches(content))
        {
            var open = content.IndexOf('{', helper.Index + helper.Length);
            if (helper.Index < at
                || open < 0
                || !string.IsNullOrWhiteSpace(content[(helper.Index + helper.Length)..open])
                || BodyEnd(content, open + 1) is not { } close
                || ReturnStatement().IsMatch(content[(open + 1)..close]))
            {
                continue;
            }

            var indent = helper.Groups["indent"].Value;
            var closeLineStart = content.LastIndexOf('\n', close) + 1;
            var braceAlone = string.IsNullOrWhiteSpace(content[closeLineStart..close]);
            var bodyEnd = braceAlone ? closeLineStart : close;

            builder.Append(content, at, helper.Index - at);
            builder.Append(indent).Append("@{").Append(newline);
            builder.Append(indent).Append("    ").Append(Content).Append(' ').Append(helper.Groups["signature"].Value.Trim());
            // The opening brace and the body as they were, then the return and the closing braces.
            builder.Append(content, helper.Index + helper.Length, bodyEnd - (helper.Index + helper.Length));
            if (!braceAlone)
            {
                builder.Append(newline);
            }

            builder.Append(indent).Append("        return ").Append(Empty).Append(';').Append(newline);
            builder.Append(indent).Append("    }").Append(newline);
            builder.Append(indent).Append('}');
            at = close + 1;
        }

        builder.Append(content, at, content.Length - at);
        var rewritten = builder.ToString();
        return rewritten == content ? file : file with { Content = rewritten };
    }

    /// <summary>The index of the <c>}</c> that closes a body starting at <paramref name="start"/>, counting braces outside quoted strings and Razor comments; or null.</summary>
    private static int? BodyEnd(string content, int start)
    {
        var depth = 1;
        for (var i = start; i < content.Length; i++)
        {
            switch (content[i])
            {
                case '@' when i + 1 < content.Length && content[i + 1] == '*':
                    var endComment = content.IndexOf("*@", i + 2, StringComparison.Ordinal);
                    if (endComment < 0)
                    {
                        return null;
                    }

                    i = endComment + 1;
                    break;
                case '"':
                    var endQuote = content.IndexOfAny(['"', '\n'], i + 1);
                    if (endQuote < 0)
                    {
                        return null;
                    }

                    i = endQuote;
                    break;
                case '{':
                    depth++;
                    break;
                case '}' when --depth == 0:
                    return i;
            }
        }

        return null;
    }

    /// <summary><c>@helper Name(params)</c> at the start of a line, with what follows it on that line.</summary>
    [GeneratedRegex(@"(?m)^(?<indent>[ \t]*)@helper[ \t]+(?<signature>[A-Za-z_][A-Za-z0-9_]*[ \t]*\([^\r\n]*\))(?=[ \t]*(?:\r?$|\{))")]
    private static partial Regex HelperLine();

    [GeneratedRegex(@"\breturn\b")]
    private static partial Regex ReturnStatement();
}
