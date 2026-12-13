using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Sets up, in a <c>Program.cs</c> written by <c>global-asax-program</c>, every <c>CurrentConfiguration</c> holder the
/// app or a project it references has, with <c>Configure(app.Configuration)</c> after <c>Build()</c> (ADR 0188).
/// </summary>
/// <remarks>
/// <c>configuration-static-accessor</c> (ADR 0165) and <c>ef6-edmx-provider</c> write a holder into the project whose
/// code reads configuration. When that project is a library, its holder's <c>Value</c> throws until the app calls
/// <c>Configure</c>, and a project codemod can only change its own project's files. This runs on the app project and
/// reads its referenced projects, so the order the projects are visited in doesn't matter. A holder already configured
/// in <c>Program.cs</c> is left; an app without such a <c>Program.cs</c> keeps the holder's own note.
/// </remarks>
public sealed class ConfigurationHolderSetupCodemod : IProjectCodemod
{
    public string Name => "configuration-holder-setup";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.TryGetValue(ConfigurationStaticAccessorCodemod.Folder(project) + "Program.cs", out var program)
        && program.StartsWith(GlobalAsaxProgramCodemod.Header, StringComparison.Ordinal)
        && project.Files.Concat(project.References.SelectMany(r => r.Files)).Any(IsHolderFile);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var programPath = ConfigurationStaticAccessorCodemod.Folder(project) + "Program.cs";
        var program = project.Files[programPath];
        var missing = project.Files.Concat(project.References.SelectMany(r => r.Files))
            .Where(IsHolderFile)
            .SelectMany(f => Holders(f.Value))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Where(h => !program.Contains($"{h}.Configure(", StringComparison.Ordinal))
            .ToList();
        if (missing.Count == 0 || ConfigurationStaticAccessorCodemod.BuildLine().Match(program) is not { Success: true } build)
        {
            return ProjectChanges.None;
        }

        var newline = program.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var text = newline + "// Referenced projects read configuration through their holders (ADR 0188)."
                   + string.Concat(missing.Select(h => $"{newline}{h}.Configure(app.Configuration);"));

        // After the holders already set up, so they stay together, or else right after Build().
        var at = build.Index + build.Length;
        var last = program.LastIndexOf(".CurrentConfiguration.Configure(app.Configuration);", StringComparison.Ordinal);
        if (last > at)
        {
            at = program.IndexOf('\n', last) is var end and >= 0 ? (end > 0 && program[end - 1] == '\r' ? end - 1 : end) : program.Length;
        }

        return new ProjectChanges(new Dictionary<string, string?>(StringComparer.Ordinal) { [programPath] = program[..at] + text + program[at..] }, []);
    }

    internal static bool IsHolderFile(KeyValuePair<string, string> file) =>
        file.Key.EndsWith(ConfigurationStaticAccessorCodemod.Holder + ".cs", StringComparison.Ordinal)
        && file.Value.Contains("public static class " + ConfigurationStaticAccessorCodemod.Holder, StringComparison.Ordinal);

    /// <summary>The holders the file declares, as <c>global::Ns.CurrentConfiguration</c>.</summary>
    internal static IEnumerable<string> Holders(string text) =>
        CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(c => c.Identifier.ValueText == ConfigurationStaticAccessorCodemod.Holder && c.Modifiers.Any(SyntaxKind.StaticKeyword)
                        && c.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "Configure"))
            .Select(c => c.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } ns
                ? $"global::{ns.Name}.{ConfigurationStaticAccessorCodemod.Holder}"
                : $"global::{ConfigurationStaticAccessorCodemod.Holder}");
}
