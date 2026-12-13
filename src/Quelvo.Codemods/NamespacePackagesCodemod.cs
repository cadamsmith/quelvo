using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// A namespace .NET Framework had built in that .NET 10 ships as a package, and the package (ADR 0159).
/// <paramref name="Except"/> lists namespaces below it that the package does not bring, so using them is not a use
/// (ADR 0174: <c>System.ServiceModel.Syndication</c> is its own package).
/// </summary>
public sealed record NamespacePackage(string Namespace, string Package, string Version, IReadOnlyList<string>? Except = null);

/// <summary>
/// Gives an SDK-style project the package a .NET Framework namespace now lives in, when its own C# code uses that
/// namespace (ADR 0159). Without it the build stops on CS0234 ("The type or namespace name 'Caching' does not exist in
/// the namespace 'System.Runtime'"), which, unlike CS1069, names no assembly a build fixer could add.
/// </summary>
/// <remarks>
/// A use is a <c>using</c> directive of the namespace (or a namespace below it), or a qualified name that starts with
/// it, found with Roslyn. The package goes after the project's last <c>PackageReference</c>, at the version the other
/// codemods pin. A project that already references the package, at any version, is left alone. Runs after
/// <c>httpruntime-cache-to-memorycache</c>, which adds the same package for code it rewrites.
/// </remarks>
public sealed class NamespacePackagesCodemod(IReadOnlyList<NamespacePackage>? packages = null) : IProjectCodemod
{
    public static IReadOnlyList<NamespacePackage> DefaultPackages { get; } =
    [
        // Bonobo Git Server and SmartStoreNET: MemoryCache and ObjectCache (ADR 0159).
        new("System.Runtime.Caching", "System.Runtime.Caching", HttpRuntimeCacheCodemod.CachingVersion),
        // Bonobo Git Server's Active Directory backend: PrincipalContext, UserPrincipal, Domain (ADR 0161). Windows-only
        // at run time, as on .NET Framework.
        new("System.DirectoryServices.AccountManagement", "System.DirectoryServices.AccountManagement", HttpRuntimeCacheCodemod.CachingVersion),
        // UC Davis Purchasing's LDAP search: SearchRequest, SearchResponse, LdapConnection (ADR 0180). Its own package, which
        // doesn't need System.DirectoryServices, so the parent's entry leaves it out (Except).
        new("System.DirectoryServices.Protocols", "System.DirectoryServices.Protocols", HttpRuntimeCacheCodemod.CachingVersion),
        new("System.DirectoryServices", "System.DirectoryServices", HttpRuntimeCacheCodemod.CachingVersion,
            ["System.DirectoryServices.Protocols"]),
        // UC Davis Purchasing's generated WCF client proxies (Service References/*/Reference.cs): ClientBase<T>,
        // EndpointAddress and the contract attributes (ADR 0174). The Http package brings Primitives. The namespaces
        // left out are not in the client packages: Syndication is its own package (forwarded-type-package adds it),
        // and the rest are server-side WCF, which .NET 10 does not have.
        new("System.ServiceModel", "System.ServiceModel.Http", WcfClientVersion,
            ["System.ServiceModel.Syndication", "System.ServiceModel.Web", "System.ServiceModel.Activation",
             "System.ServiceModel.Routing", "System.ServiceModel.Discovery"]),
        // Orchard's build tasks (MSBuild.Orchard.Tasks): Task, ITaskItem, [Required], [Output] (ADR 0206). The old-style
        // references (Microsoft.Build.Utilities.v4.0) named GAC assemblies; .NET 10 gets them as packages. Utilities.Core
        // brings Framework, but code that uses only Framework gets that package by itself.
        new("Microsoft.Build.Utilities", "Microsoft.Build.Utilities.Core", MSBuildVersion),
        new("Microsoft.Build.Framework", "Microsoft.Build.Framework", MSBuildVersion),
    ];

    /// <summary>
    /// The MSBuild packages' last release with a <c>net10.0</c> build (ADR 0206); later ones target <c>net11.0</c> and fall
    /// back to <c>netstandard2.0</c> on .NET 10.
    /// </summary>
    internal const string MSBuildVersion = "18.3.3";

    /// <summary>The WCF client packages' release for <c>net10.0</c> (ADR 0174). They are versioned apart from the runtime.</summary>
    internal const string WcfClientVersion = "10.1.0";

    private readonly IReadOnlyList<NamespacePackage> _packages = packages ?? DefaultPackages;

    public string Name => "namespace-packages";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal) && Needed(project).Any();

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!project.ProjectText.Contains("Sdk=", StringComparison.Ordinal))
        {
            return ProjectChanges.None;
        }

        var text = project.ProjectText;
        foreach (var package in Needed(project))
        {
            text = ProjectFilePackages.WithPackage(text, package.Package, package.Version);
        }

        return text == project.ProjectText
            ? ProjectChanges.None
            : new ProjectChanges(new Dictionary<string, string?> { [project.ProjectFile] = text }, []);
    }

    /// <summary>The packages whose namespace the project's code uses and whose package it does not reference yet.</summary>
    private IEnumerable<NamespacePackage> Needed(ProjectSnapshot project) =>
        _packages.Where(p => !References(project.ProjectText, p.Package) && Uses(project, p));

    private static bool References(string projectText, string package) =>
        Regex.IsMatch(projectText, $@"<PackageReference\s+(?:Include|Update)\s*=\s*""{Regex.Escape(package)}""", RegexOptions.IgnoreCase);

    /// <summary>
    /// A <c>using</c> of the namespace or one below it, or a name in code that starts with it. Only whole names count,
    /// so <c>System.ServiceModel.Syndication.SyndicationFeed</c> is not a use of <c>System.ServiceModel</c>.
    /// </summary>
    private static bool Uses(ProjectSnapshot project, NamespacePackage package) =>
        project.Files.Any(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                               && f.Value.Contains(package.Namespace, StringComparison.Ordinal)
                               && CSharpSyntaxTree.ParseText(f.Value).GetRoot().DescendantNodes().Any(n => n switch
                               {
                                   UsingDirectiveSyntax { Name: { } name } => Counts(name.ToString(), package),
                                   QualifiedNameSyntax or MemberAccessExpressionSyntax
                                       when n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                                            && n.Parent is not (QualifiedNameSyntax or MemberAccessExpressionSyntax)
                                       => Counts(Regex.Replace(n.ToString(), @"\s+", ""), package),
                                   _ => false,
                               }));

    private static bool Counts(string name, NamespacePackage package)
    {
        name = name.StartsWith("global::", StringComparison.Ordinal) ? name["global::".Length..] : name;
        return IsOrUnder(name, package.Namespace) && !(package.Except ?? []).Any(e => IsOrUnder(name, e));
    }

    private static bool IsOrUnder(string name, string ns) =>
        name == ns || name.StartsWith(ns + ".", StringComparison.Ordinal);
}
