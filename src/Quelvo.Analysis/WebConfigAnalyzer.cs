using System.Xml.Linq;
using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>
/// A rule a single <c>Web.config</c> can trigger. <see cref="Message"/> may hold <c>{count}</c> and <c>{names}</c>;
/// <see cref="Recipe"/>, when set, is appended as a pointer. <see cref="Trigger"/> names the check, so the site's
/// blocker scan can implement the same one (ADR 0056).
/// </summary>
public sealed record WebConfigRule(string RuleId, string Trigger, Severity Severity, string Title, string Message, string? Recipe = null)
{
    public string Format(int count = 1, string names = "") =>
        Message.Replace("{count}", count.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{names}", names, StringComparison.Ordinal)
        + (Recipe is null ? "" : $" See {Recipe}.");
}

/// <summary>
/// Flags what a project's <c>Web.config</c> says about the migration.
/// Findings carry element names, module names, the authentication mode and counts; keys, connection strings and app
/// settings are never read into findings.
/// </summary>
public sealed class WebConfigAnalyzer : IAnalyzer
{
    public static WebConfigRule MachineKey { get; } = new("QV4001", "machineKey", Severity.Medium,
        "machineKey → ASP.NET Core Data Protection",
        "A machine key is configured. Cookies, tokens and anything else protected with it cannot be read by the migrated app; "
        + "plan for everyone to sign in again, and find any stored data encrypted with it.");

    public static WebConfigRule HttpModules { get; } = new("QV4003", "httpModules", Severity.Medium,
        "HttpModules registered in Web.config → middleware",
        "{count} module(s): {names}. Each needs a middleware equivalent at the right place in the pipeline.",
        "recipes/httpmodules-to-middleware.md");

    public static WebConfigRule FormsAuthentication { get; } = new("QV4004", "formsAuthentication", Severity.Medium,
        "Forms authentication → cookie authentication",
        "authentication mode is Forms.",
        "recipes/forms-auth-to-cookie-auth.md");

    public static WebConfigRule MembershipProviders { get; } = new("QV4005", "membershipProviders", Severity.Medium,
        "Membership/Role providers configured → ASP.NET Core Identity",
        "Configured: {names}. Check they are really used before planning the work; project templates leave these behind.",
        "recipes/membership-to-identity.md");

    /// <summary>The rules one pasted <c>Web.config</c> can trigger; QV4002 needs the transform files beside it.</summary>
    public static IReadOnlyList<WebConfigRule> SingleFileRules { get; } =
        [MachineKey, HttpModules, FormsAuthentication, MembershipProviders];

    public string Name => "web-config";

    public void Analyze(AnalysisContext context)
    {
        foreach (var project in context.Projects)
        {
            var projectDir = Path.GetDirectoryName(context.Absolute(project.Path))!;
            if (!Directory.Exists(projectDir))
            {
                continue;
            }

            var configs = Directory.EnumerateFiles(projectDir, "*.config", SearchOption.TopDirectoryOnly)
                .Where(f => Path.GetFileName(f).StartsWith("web.", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .ToList();

            var main = configs.FirstOrDefault(f => Path.GetFileName(f).Equals("web.config", StringComparison.OrdinalIgnoreCase));
            var transforms = configs.Where(f => f != main).ToList();

            if (transforms.Count > 0)
            {
                context.Findings.Add(new Finding(
                    "QV4002", Severity.Low, "Config transforms → appsettings.{Environment}.json",
                    $"{transforms.Count} Web.*.config transform(s). Transform logic has no equivalent; each environment file overrides whole values.",
                    project.Path, context.Relative(transforms[0]), transforms.Count));
            }

            if (main is null || Load(main) is not { } root)
            {
                continue;
            }

            var location = context.Relative(main);
            void Add(WebConfigRule rule, int count = 1, string names = "") =>
                context.Findings.Add(new Finding(
                    rule.RuleId, rule.Severity, rule.Title, rule.Format(count, names), project.Path, location, count));

            if (root.Descendants("machineKey").Any())
            {
                Add(MachineKey);
            }

            var modules = root.Descendants()
                .Where(e => e.Name.LocalName is "httpModules" or "modules")
                .SelectMany(e => e.Elements("add"))
                .Select(e => e.Attribute("name")?.Value)
                .Where(n => !string.IsNullOrEmpty(n))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (modules.Count > 0)
            {
                Add(HttpModules, modules.Count,
                    string.Join(", ", modules.Take(6)) + (modules.Count > 6 ? " and more" : ""));
            }

            if (root.Descendants("authentication").Any(e => string.Equals(e.Attribute("mode")?.Value, "Forms", StringComparison.OrdinalIgnoreCase)))
            {
                Add(FormsAuthentication);
            }

            var providers = new[] { "membership", "roleManager", "profile" }
                .Where(name => root.Descendants(name).Any())
                .ToList();
            if (providers.Count > 0)
            {
                Add(MembershipProviders, names: string.Join(", ", providers));
            }
        }
    }

    private static XElement? Load(string path)
    {
        try
        {
            return XDocument.Load(path).Root;
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }
}
