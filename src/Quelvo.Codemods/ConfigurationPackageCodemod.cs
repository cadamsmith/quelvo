using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a project that is not a web app the package <c>IConfiguration</c> comes from, when its code names it
/// (ADR 0156). <c>configuration-injection</c> is a one-file codemod, so it can't add the package itself. A web app gets
/// <c>IConfiguration</c> from the Web SDK, but a class library does not.
/// </summary>
/// <remarks>
/// <para>Runs right after <c>configuration-injection</c>, on SDK-style projects that are not on the Web SDK. It adds
/// <c>Microsoft.Extensions.Configuration.Abstractions</c> when the project's own C# code names <c>IConfiguration</c>
/// (Roslyn, so comments and strings don't count) and nothing in the project file already brings it: a
/// <c>FrameworkReference</c> to <c>Microsoft.AspNetCore.App</c>, or a <c>PackageReference</c> to any
/// <c>Microsoft.Extensions.Configuration</c> package, all of which depend on the abstractions.</para>
/// <para>It names no code and leaves notes for nothing: whatever builds the class must now pass an
/// <c>IConfiguration</c>, which the compiler reports.</para>
/// </remarks>
public sealed partial class ConfigurationPackageCodemod : IProjectCodemod
{
    /// <summary>The runtime package release <c>binary-formatter-compat</c> and <c>httpruntime-cache-to-memorycache</c> pin too.</summary>
    internal const string AbstractionsVersion = "10.0.16";

    private const string Package = "Microsoft.Extensions.Configuration.Abstractions";

    public string Name => "configuration-package";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && !WebSdk().IsMatch(project.ProjectText)
        && !AspNetCoreFramework().IsMatch(project.ProjectText)
        && !ConfigurationPackage().IsMatch(project.ProjectText)
        && NamesIConfiguration(project);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var text = ProjectFilePackages.WithPackage(project.ProjectText, Package, AbstractionsVersion);
        return text == project.ProjectText
            ? ProjectChanges.None
            : new ProjectChanges(new Dictionary<string, string?> { [project.ProjectFile] = text }, []);
    }

    private static bool NamesIConfiguration(ProjectSnapshot project) =>
        project.Files.Any(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                               && f.Value.Contains("IConfiguration", StringComparison.Ordinal)
                               && CSharpSyntaxTree.ParseText(f.Value).GetRoot().DescendantNodes().OfType<IdentifierNameSyntax>()
                                   .Any(n => n.Identifier.ValueText == "IConfiguration"));

    [GeneratedRegex(@"<Project\s[^>]*\bSdk\s*=\s*""Microsoft\.NET\.Sdk\.Web""", RegexOptions.IgnoreCase)]
    private static partial Regex WebSdk();

    [GeneratedRegex(@"<FrameworkReference\s+Include\s*=\s*""Microsoft\.AspNetCore\.App""", RegexOptions.IgnoreCase)]
    private static partial Regex AspNetCoreFramework();

    [GeneratedRegex(@"<PackageReference\s+(?:Include|Update)\s*=\s*""Microsoft\.Extensions\.Configuration(\.[\w.]+)?""", RegexOptions.IgnoreCase)]
    private static partial Regex ConfigurationPackage();
}
