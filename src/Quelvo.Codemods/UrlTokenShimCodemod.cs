using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// <c>HttpServerUtility.UrlTokenEncode</c>/<c>UrlTokenDecode</c> (and <c>Server.UrlToken*</c>) become
/// <c>UrlToken.Encode</c>/<c>Decode</c>, a project-internal copy of System.Web's format (ADR 0209).
/// </summary>
/// <remarks>
/// <para>ASP.NET Core's nearest match, <c>WebEncoders.Base64UrlEncode</c>, leaves off the digit System.Web appends for
/// the number of <c>=</c> padding characters it dropped. Tokens an app has already stored (blob paths, sign-on tokens,
/// cache keys) would stop matching, so the format is kept: <c>+</c> → <c>-</c>, <c>/</c> → <c>_</c>, padding dropped and
/// counted in a last digit; <c>""</c> for no bytes; <c>Decode</c> gives null for a bad last digit.</para>
/// <para>Any SDK-style project, test projects too: the class is <c>internal</c>, so a library's and its tests' copies
/// don't conflict. It goes in the project folder as <c>UrlToken.cs</c>, in the root namespace; files outside that
/// namespace get a <c>using</c>. A project that already has a <c>UrlToken</c> of its own is left with a note.</para>
/// </remarks>
public sealed partial class UrlTokenShimCodemod : IProjectCodemod
{
    private const string Type = "UrlToken";
    private const string TypeFile = Type + ".cs";
    private const string Marker = "(ADR 0209)";

    public string Name => "url-token-shim";

    public bool CanApply(ProjectSnapshot project) =>
        SdkStyle().IsMatch(project.ProjectText)
        && project.Files.Any(f => IsSource(f.Key) && (f.Value.Contains("UrlTokenEncode", StringComparison.Ordinal) || f.Value.Contains("UrlTokenDecode", StringComparison.Ordinal)));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = project.ProjectFile.Contains('/', StringComparison.Ordinal) ? project.ProjectFile[..(project.ProjectFile.LastIndexOf('/') + 1)] : "";
        var typePath = folder + TypeFile;
        var ours = project.Files.TryGetValue(typePath, out var existing) && existing.Contains(Marker, StringComparison.Ordinal);
        var sources = project.Files.Where(f => IsSource(f.Key) && f.Key != typePath).OrderBy(f => f.Key, StringComparer.Ordinal).ToList();

        if (!ours && existing is not null)
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: UrlTokenEncode/Decode are left: the project already has a file named {TypeFile}."]);
        }

        var rootNamespace = RootNamespace(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content) in sources)
        {
            if (!content.Contains("UrlToken", StringComparison.Ordinal))
            {
                continue;
            }

            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            if (root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => t.Identifier.ValueText == Type))
            {
                return new ProjectChanges(new Dictionary<string, string?>(),
                    [$"{project.ProjectFile}: UrlTokenEncode/Decode are left: the project already has a type or file named {Type}."]);
            }

            var edits = root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Select(i => i.Expression)
                .OfType<MemberAccessExpressionSyntax>()
                .Where(a => a.Name.Identifier.ValueText is "UrlTokenEncode" or "UrlTokenDecode" && IsServerUtility(a.Expression))
                .Select(a => (a.Span, $"{Type}.{a.Name.Identifier.ValueText[8..]}"))
                .ToList();
            if (edits.Count == 0)
            {
                continue;
            }

            if ((root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                 || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)))
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), rootNamespace) is { } usings)
            {
                edits.Add(usings);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        if (files.Count == 0)
        {
            return ProjectChanges.None;
        }

        if (!ours)
        {
            files[typePath] = TypeText(rootNamespace, ConstructorInjection.NewlineOf(project.ProjectText));
        }

        return new ProjectChanges(files, []);
    }

    /// <summary><c>HttpServerUtility</c> (qualified or not), or a <c>Server</c> property (<c>Server</c>, <c>context.Server</c>).</summary>
    private static bool IsServerUtility(ExpressionSyntax receiver) => receiver switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "HttpServerUtility" or "Server" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Server" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpServerUtility" } access => access.Expression.ToString().Replace("global::", "", StringComparison.Ordinal) == "System.Web",
        _ => false,
    };

    private static string RootNamespace(ProjectSnapshot project)
    {
        if (RootNamespaceElement().Match(project.ProjectText) is { Success: true } match)
        {
            return match.Groups["value"].Value.Trim();
        }

        var name = project.ProjectFile[(project.ProjectFile.LastIndexOf('/') + 1)..];
        return name[..name.LastIndexOf('.')];
    }

    private static string TypeText(string rootNamespace, string newline)
    {
        string[] lines =
        [
            "#nullable disable",
            "",
            "using System;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            $"    /// Was System.Web's HttpServerUtility.UrlTokenEncode/UrlTokenDecode {Marker}, in the same format, so tokens",
            "    /// stored before the migration still match: base64 with '-' for '+', '_' for '/', and the count of dropped '='",
            "    /// padding characters as a last digit. ASP.NET Core's WebEncoders.Base64UrlEncode leaves that digit off.",
            "    /// </summary>",
            $"    internal static class {Type}",
            "    {",
            "        public static string Encode(byte[] input)",
            "        {",
            "            if (input == null)",
            "            {",
            "                throw new ArgumentNullException(nameof(input));",
            "            }",
            "",
            "            if (input.Length < 1)",
            "            {",
            "                return string.Empty;",
            "            }",
            "",
            "            var base64 = Convert.ToBase64String(input);",
            "            var end = base64.Length;",
            "            while (end > 0 && base64[end - 1] == '=')",
            "            {",
            "                end--;",
            "            }",
            "",
            "            var token = new char[end + 1];",
            "            for (var i = 0; i < end; i++)",
            "            {",
            "                token[i] = base64[i] switch { '+' => '-', '/' => '_', var c => c };",
            "            }",
            "",
            "            token[end] = (char)('0' + (base64.Length - end));",
            "            return new string(token);",
            "        }",
            "",
            "        public static byte[] Decode(string input)",
            "        {",
            "            if (input == null)",
            "            {",
            "                throw new ArgumentNullException(nameof(input));",
            "            }",
            "",
            "            var length = input.Length;",
            "            if (length < 1)",
            "            {",
            "                return Array.Empty<byte>();",
            "            }",
            "",
            "            var padding = input[length - 1] - '0';",
            "            if (padding < 0 || padding > 10)",
            "            {",
            "                return null;",
            "            }",
            "",
            "            var base64 = new char[length - 1 + padding];",
            "            for (var i = 0; i < length - 1; i++)",
            "            {",
            "                base64[i] = input[i] switch { '-' => '+', '_' => '/', var c => c };",
            "            }",
            "",
            "            for (var i = length - 1; i < base64.Length; i++)",
            "            {",
            "                base64[i] = '=';",
            "            }",
            "",
            "            return Convert.FromBase64CharArray(base64, 0, base64.Length);",
            "        }",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk", RegexOptions.IgnoreCase)]
    private static partial Regex SdkStyle();

    [GeneratedRegex(@"<RootNamespace>(?<value>[^<]+)</RootNamespace>")]
    private static partial Regex RootNamespaceElement();
}
