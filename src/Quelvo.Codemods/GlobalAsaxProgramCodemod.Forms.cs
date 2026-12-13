using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// How <c>Web.config</c>'s <c>&lt;forms&gt;</c> becomes cookie authentication (ADR 0123): the sign-in page, the cookie's
/// name, lifetime and sliding renewal, and the environments whose transform set <c>requireSSL</c>.
/// </summary>
internal sealed record FormsSetup(string LoginPath, string CookieName, int TimeoutMinutes, bool Sliding, bool SecureEverywhere, IReadOnlyList<string> SecureEnvironments);

public sealed partial class GlobalAsaxProgramCodemod
{
    /// <summary><c>&lt;forms&gt;</c> attributes this reads, and those it accepts only at their default.</summary>
    private static readonly HashSet<string> FormsAttributes = new(StringComparer.Ordinal) { "loginUrl", "name", "timeout", "slidingExpiration", "requireSSL" };

    private static readonly Dictionary<string, string[]> FormsDefaults = new(StringComparer.Ordinal)
    {
        ["path"] = ["/"],
        ["protection"] = ["All"],
        ["cookieless"] = ["UseDeviceProfile", "UseCookies", "AutoDetect"],
    };

    /// <summary>What cookie authentication does differently from forms authentication, for the note (ADR 0123).</summary>
    private const string FormsNote = "Program.cs: cookie authentication is set up from Web.config's <forms> (ADR 0123). Users sign in again: "
                                     + "the new app cannot read forms cookies. Sign-in code must use SignInAsync on the cookie scheme "
                                     + "(see the forms-auth-to-cookie-auth recipe). Two answers differ: the redirect to the sign-in page is "
                                     + "an absolute URL with upper-case escapes (http://host/Account/Login?ReturnUrl=%2F...), and a request "
                                     + "with X-Requested-With: XMLHttpRequest gets a 401 instead of the redirect.";

    private sealed partial class Translation
    {
        /// <summary>
        /// The cookie authentication <c>&lt;authentication mode="Forms"&gt;</c> sets up, or null when the mode is not Forms,
        /// or with a note when <c>&lt;forms&gt;</c> or a transform of it holds something this does not translate.
        /// </summary>
        private FormsSetup? Forms()
        {
            if (Config("Web.config") is not { } root
                || root.Elements().Where(e => e.Name.LocalName == "system.web").Elements().FirstOrDefault(e => e.Name.LocalName == "authentication") is not { } authentication
                || !string.Equals(authentication.Attribute("mode")?.Value, "Forms", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var forms = authentication.Elements().FirstOrDefault(e => e.Name.LocalName == "forms");
            var problems = new List<string>();
            if (authentication.Elements().Any(e => e.Name.LocalName != "forms") || forms?.HasElements == true)
            {
                problems.Add("it has child elements (such as <credentials>)");
            }

            foreach (var attribute in forms?.Attributes() ?? [])
            {
                var name = attribute.Name.LocalName;
                if (!FormsAttributes.Contains(name)
                    && !(FormsDefaults.TryGetValue(name, out var allowed) && allowed.Contains(attribute.Value, StringComparer.OrdinalIgnoreCase)))
                {
                    problems.Add($"{name}=\"{attribute.Value}\"");
                }
            }

            var loginUrl = forms?.Attribute("loginUrl")?.Value ?? "login.aspx";
            var path = loginUrl.StartsWith("~/", StringComparison.Ordinal) ? loginUrl[1..]
                : loginUrl.StartsWith('/') ? loginUrl
                : loginUrl.Contains(':', StringComparison.Ordinal) || loginUrl.StartsWith('~') ? null
                : "/" + loginUrl;
            if (path is null || path.Contains('?', StringComparison.Ordinal))
            {
                problems.Add($"loginUrl=\"{loginUrl}\" (ASP.NET Core's LoginPath is a path in the app)");
            }

            var timeoutText = forms?.Attribute("timeout")?.Value ?? "30";
            if (!int.TryParse(timeoutText, out var timeout) || timeout <= 0)
            {
                problems.Add($"timeout=\"{timeoutText}\"");
            }

            var slidingText = forms?.Attribute("slidingExpiration")?.Value ?? "true";
            if (!bool.TryParse(slidingText, out var sliding))
            {
                problems.Add($"slidingExpiration=\"{slidingText}\"");
            }

            var secureText = forms?.Attribute("requireSSL")?.Value ?? "false";
            if (!bool.TryParse(secureText, out var secure))
            {
                problems.Add($"requireSSL=\"{secureText}\"");
            }

            // A transform may set requireSSL for its environment (Release → Production, as webconfig-to-appsettings maps it).
            var environments = new List<string>();
            foreach (var (transformPath, environment) in WebConfigToAppSettingsCodemod.Transforms(project))
            {
                if (Config(transformPath) is not { } transform
                    || transform.Elements().Where(e => e.Name.LocalName == "system.web").Elements().Where(e => e.Name.LocalName == "authentication")
                        .Elements().FirstOrDefault(e => e.Name.LocalName == "forms") is not { } changed)
                {
                    continue;
                }

                var set = changed.Attributes().Where(a => a.Name.NamespaceName.Length == 0).ToList();
                if (changed.Attributes().FirstOrDefault(a => a.Name.LocalName == "Transform")?.Value != "SetAttributes"
                    || set.Any(a => a.Name.LocalName != "requireSSL") || !bool.TryParse(set.FirstOrDefault()?.Value, out var transformed))
                {
                    problems.Add($"{transformPath} changes <forms> other than by setting requireSSL");
                    continue;
                }

                if (transformed != secure)
                {
                    environments.Add(environment);
                }
            }

            if (secure && environments.Count > 0)
            {
                problems.Add("a transform turns requireSSL off");
            }

            if (problems.Count > 0)
            {
                _notes.Add("Program.cs: Web.config uses forms authentication, but the codemod cannot set up cookie authentication from its "
                           + "<forms>: " + string.Join("; ", problems) + ". Add AddAuthentication().AddCookie(...) and UseAuthentication() "
                           + "by hand (see the forms-auth-to-cookie-auth recipe).");
                return null;
            }

            return new FormsSetup(path!, forms?.Attribute("name")?.Value ?? ".ASPXAUTH", timeout, sliding, secure, environments);
        }

        /// <summary>
        /// A Web.config connection string names <c>|DataDirectory|</c>. ASP.NET pointed it at App_Data for every app; on
        /// ASP.NET Core nothing sets it, so the providers that expand it (SqlClient, SQLite) look elsewhere.
        /// </summary>
        private bool UsesDataDirectory() =>
            Config("Web.config")?.Elements().FirstOrDefault(e => e.Name.LocalName == "connectionStrings") is { } strings
            && strings.Elements().Any(e => e.Name.LocalName == "add"
                                           && (e.Attribute("connectionString")?.Value ?? "").Contains("|DataDirectory|", StringComparison.OrdinalIgnoreCase));

        /// <summary>A config file of the project, parsed, by local names; null when it is missing or not XML.</summary>
        private XElement? Config(string path)
        {
            var file = project.Files.FirstOrDefault(f => string.Equals(f.Key, path, StringComparison.OrdinalIgnoreCase));
            if (file.Value is not { } text)
            {
                return null;
            }

            try
            {
                return XDocument.Parse(text).Root;
            }
            catch (XmlException)
            {
                return null;
            }
        }

        /// <summary>Program.cs lines that set up cookie authentication as <c>&lt;forms&gt;</c> configured it, before <c>builder.Build()</c>.</summary>
        private static string FormsServices(FormsSetup forms)
        {
            var secure = forms.SecureEverywhere ? "CookieSecurePolicy.Always"
                : forms.SecureEnvironments.Count == 0 ? "CookieSecurePolicy.None"
                : string.Join(" || ", forms.SecureEnvironments.Select(e => e switch
                {
                    "Production" => "builder.Environment.IsProduction()",
                    "Staging" => "builder.Environment.IsStaging()",
                    "Development" => "builder.Environment.IsDevelopment()",
                    _ => $"builder.Environment.IsEnvironment({Quote(e)})",
                })) + " ? CookieSecurePolicy.Always : CookieSecurePolicy.None";
            var text = new StringBuilder();
            text.AppendLine("// Was <forms> in Web.config: cookie authentication with its sign-in page, cookie name and lifetime (ADR 0123).");
            text.AppendLine("builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)");
            text.AppendLine("    .AddCookie(options =>");
            text.AppendLine("    {");
            text.AppendLine($"        options.LoginPath = {Quote(forms.LoginPath)};");
            text.AppendLine($"        options.Cookie.Name = {Quote(forms.CookieName)};");
            text.AppendLine($"        options.ExpireTimeSpan = TimeSpan.FromMinutes({forms.TimeoutMinutes});");
            text.AppendLine($"        options.SlidingExpiration = {(forms.Sliding ? "true" : "false")};");
            if (forms.SecureEnvironments.Count > 0)
            {
                text.AppendLine($"        // requireSSL: set by the Web.config transform for {string.Join(" and ", forms.SecureEnvironments)}.");
            }

            text.AppendLine($"        options.Cookie.SecurePolicy = {secure};");
            text.AppendLine("    });");
            return text.ToString();
        }
    }
}
