using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;

namespace Quelvo.Codemods;

/// <summary>
/// Rewrites <c>@name</c> member names of anonymous objects inside a view's <c>@{ }</c> code blocks (ADR 0160). MVC 5's
/// Razor read <c>new { @id = "x" }</c> there as C#'s verbatim identifier. ASP.NET Core's Razor reads <c>@id</c> as a
/// transition to output (<c>Write(id)</c>), which breaks the braces of the generated method, so the rest of the view
/// fails to compile; for a keyword it reports RZ1007 ("class" is a reserved word).
/// </summary>
/// <remarks>
/// <para>In an <c>@{ }</c> block, on a C# line (not one that starts with <c>@</c> or <c>&lt;</c>, which are output and
/// markup), a member name right after <c>{</c> or <c>,</c> and before <c>=</c> loses its <c>@</c>: <c>@id =</c> →
/// <c>id =</c>. A C# keyword can't do without it, so it becomes <c>@@class</c>, which Razor turns back into
/// <c>@class</c> in the generated C#. Both were checked by compiling the view on .NET 10.</para>
/// <para>Only <c>@{ }</c> blocks are rewritten: the shape seen in the corpus. Names in <c>@Html.X(..., new { @class = "c" })</c>
/// expressions are left, since Razor parses those as C# already, and so are names inside a call's parentheses on a
/// C# line of the block (<c>Html.ActionLink(..., new { @class = "c" })</c>): there <c>@@class</c> breaks the view.</para>
/// </remarks>
public sealed partial class RazorCodeBlockVerbatimNamesCodemod : ICodemod
{
    public string Name => "razor-code-block-verbatim-names";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("@{", StringComparison.Ordinal)
        && MemberName().IsMatch(file.Content);

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var builder = new StringBuilder(content.Length);
        var at = 0;
        foreach (Match open in BlockOpen().Matches(content))
        {
            if (open.Index < at || BlockEnd(content, open.Index + open.Length) is not { } end)
            {
                continue;
            }

            builder.Append(content, at, open.Index + open.Length - at);
            builder.Append(Rewrite(content[(open.Index + open.Length)..end]));
            at = end;
        }

        builder.Append(content, at, content.Length - at);
        var rewritten = builder.ToString();
        return rewritten == content ? file : file with { Content = rewritten };
    }

    /// <summary>The block's C# lines with their member names rewritten; output and markup lines as they were.</summary>
    private static string Rewrite(string block) =>
        LineWithBreak().Replace(block, line =>
        {
            var trimmed = line.Value.TrimStart();
            return trimmed.StartsWith('@') || trimmed.StartsWith('<')
                ? line.Value
                : MemberName().Replace(line.Value, m =>
                {
                    // Inside a call's parentheses Razor already reads C#, verbatim names included: left.
                    if (OpenParentheses(line.Value, m.Index) > 0)
                    {
                        return m.Value;
                    }

                    var name = m.Groups["name"].Value;
                    var replacement = SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@@" + name : name;
                    return m.Groups["before"].Value + replacement;
                });
        });

    /// <summary>How many <c>(</c> are open on <paramref name="line"/> before <paramref name="end"/>, outside strings.</summary>
    private static int OpenParentheses(string line, int end)
    {
        var depth = 0;
        var inString = false;
        for (var i = 0; i < end; i++)
        {
            var c = line[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
            }
            else if (c == '"')
            {
                inString = true;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
            }
        }

        return depth;
    }

    /// <summary>The index of the <c>}</c> that closes a block whose body starts at <paramref name="start"/>, or null.</summary>
    private static int? BlockEnd(string content, int start)
    {
        var depth = 1;
        var inString = false;
        for (var i = start; i < content.Length; i++)
        {
            var c = content[i];
            if (inString)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c is '"' or '\n')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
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

    /// <summary>An <c>@{</c> that opens a code block: alone on its line, or followed by a line break.</summary>
    [GeneratedRegex(@"(?m)^[ \t]*@\{[ \t]*\r?$")]
    private static partial Regex BlockOpen();

    [GeneratedRegex(@"(?<before>[{,]\s*)@(?<name>[A-Za-z_][A-Za-z0-9_]*)(?=\s*=(?!=))")]
    private static partial Regex MemberName();

    [GeneratedRegex(@"[^\n]*\n?")]
    private static partial Regex LineWithBreak();
}
