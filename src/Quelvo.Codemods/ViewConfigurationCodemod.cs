using System.Text;
using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>
/// Configuration reads in views (ADR 0180): <c>ConfigurationManager.AppSettings[key]</c> or
/// <c>WebConfigurationManager.AppSettings[key]</c>, simple or qualified, and <c>AppSettings.Get(key)</c>, become
/// <c>Configuration[key]</c>, read from an injected <c>IConfiguration</c>, as <c>configuration-injection</c> does for
/// classes (ADR 0042).
/// </summary>
/// <remarks>
/// <para>Left as they were, such reads either fail to compile (<c>System.Web.Configuration</c> is gone) or, when a
/// package brings <c>System.Configuration.ConfigurationManager</c> (EF 6.5 does), compile and read null: ASP.NET Core
/// has no web.config to read. <c>webconfig-to-appsettings</c> moved the values to appsettings.json under the same keys.</para>
/// <para>The view gets <c>@inject Microsoft.Extensions.Configuration.IConfiguration Configuration</c> after its leading
/// directives, and loses <c>@using System.Configuration</c> and <c>@using System.Web.Configuration</c> when nothing else
/// in it names <c>ConfigurationManager</c>. A view that already names something <c>Configuration</c> is left.</para>
/// </remarks>
public sealed partial class ViewConfigurationCodemod : ICodemod
{
    private const string Inject = "@inject Microsoft.Extensions.Configuration.IConfiguration Configuration";

    public string Name => "view-configuration";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("ConfigurationManager.AppSettings", StringComparison.Ordinal);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file) || OwnConfiguration().IsMatch(file.Content))
        {
            return file;
        }

        var content = file.Content;
        var edits = new List<(int Start, int Length, string Text)>();
        foreach (Match match in Read().Matches(content))
        {
            if (match.Index > 1 && content[match.Index - 1] == '@' && content[match.Index - 2] == '@')
            {
                continue; // @@ writes an @: what follows is text.
            }

            var open = match.Index + match.Length - 1;
            var close = Close(content, open);
            if (close is null)
            {
                continue;
            }

            var key = content[(open + 1)..close.Value];
            edits.Add((match.Index, close.Value + 1 - match.Index, $"Configuration[{key}]"));
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var builder = new StringBuilder(content);
        foreach (var (start, length, text) in edits.OrderByDescending(e => e.Start))
        {
            builder.Remove(start, length).Insert(start, text);
        }

        var result = builder.ToString();
        if (!result.Contains("ConfigurationManager", StringComparison.Ordinal))
        {
            result = ConfigurationUsing().Replace(result, "${bom}");
        }

        var newline = result.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        // After the leading directives, or at the top; after a byte-order mark either way.
        var directives = LeadingDirectives().Match(result);
        var at = directives.Success ? directives.Index + directives.Length : result.StartsWith('\uFEFF') ? 1 : 0;
        result = result.Insert(at, Inject + newline);
        return file with { Content = result };
    }

    /// <summary>The index of the bracket or parenthesis that closes the one at <paramref name="open"/>, outside strings; null if none.</summary>
    private static int? Close(string content, int open)
    {
        var (opening, closing) = content[open] == '[' ? ('[', ']') : ('(', ')');
        var depth = 0;
        var inString = false;
        for (var i = open; i < content.Length && content[i] != '\n'; i++)
        {
            var c = content[i];
            if (c == '"' && content[i - 1] != '\\')
            {
                inString = !inString;
            }
            else if (!inString && c == opening)
            {
                depth++;
            }
            else if (!inString && c == closing && --depth == 0)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary><c>[System.[Web.]Configuration.][Web]ConfigurationManager.AppSettings[</c> or <c>.AppSettings.Get(</c>.</summary>
    [GeneratedRegex(@"(?<![\w.])(?:global::)?(?:System\.(?:Web\.)?Configuration\.)?(?:Web)?ConfigurationManager\s*\.\s*AppSettings\s*(?:\[|\.\s*Get\s*\()")]
    private static partial Regex Read();

    /// <summary>A <c>@using</c> of either configuration namespace, with its line; a byte-order mark before it stays.</summary>
    [GeneratedRegex(@"^(?<bom>\uFEFF?)[ \t]*@using[ \t]+System\.(?:Web\.)?Configuration;?[ \t]*\r?\n", RegexOptions.Multiline)]
    private static partial Regex ConfigurationUsing();

    /// <summary>The view's leading run of <c>@model</c>, <c>@using</c>, <c>@inherits</c> and <c>@inject</c> lines.</summary>
    [GeneratedRegex(@"\A\uFEFF?(?:[ \t]*@(?:model|using|inherits|inject)\b[^\n]*\n)+")]
    private static partial Regex LeadingDirectives();

    /// <summary>
    /// Something the view already calls <c>Configuration</c>: not <c>System.Configuration</c>, a longer name, or a quoted
    /// string (<c>w['Configuration']</c> in a script).
    /// </summary>
    [GeneratedRegex(@"(?<![\w.'""])Configuration(?![\w'""])")]
    private static partial Regex OwnConfiguration();
}
