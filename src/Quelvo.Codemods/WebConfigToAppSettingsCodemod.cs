using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// Moves the root <c>Web.config</c>'s <c>&lt;appSettings&gt;</c> and <c>&lt;connectionStrings&gt;</c> to
/// <c>appsettings.json</c>, and each <c>Web.X.config</c> transform of them to <c>appsettings.{Environment}.json</c>
/// (#2 "web.config → appsettings.json"; eShop MVC log entries 16 and 17; ADR 0047).
/// </summary>
/// <remarks>
/// <para>Only the <c>Web.config</c> next to the project file, or a test project's <c>App.config</c> (ADR 0237;
/// <c>test-configuration</c> copies the file to the test output), and only when the project has no <c>appsettings.json</c>
/// yet: merging into one is a judgment call, so that case gets a note.</para>
/// <list type="bullet">
/// <item>Connection strings go under <c>ConnectionStrings</c> (<c>GetConnectionString("X")</c>), and the
/// <c>providerName</c>s that are set under <c>ConnectionStringProviders</c>, by the same names (ADR 0235); app settings become
/// top-level keys with their names as they are (<c>"Fleet:Environment"</c> stays one flat key, which reads the same as
/// a nested one). <c>&lt;clear/&gt;</c> and <c>&lt;remove&gt;</c> are applied; a later <c>&lt;add&gt;</c> of the same
/// key (any case) wins, as in <c>ConfigurationManager</c>.</item>
/// <item>Every value is written as a JSON string, as it was in XML: a JSON <c>false</c> reads back through
/// <c>IConfiguration</c> as <c>"False"</c>, which would silently change a string comparison.</item>
/// <item>The MVC 5 template keys (<c>webpages:*</c>, and <c>ClientValidationEnabled</c> /
/// <c>UnobtrusiveJavaScriptEnabled</c> when <c>true</c>) are dropped. When <c>false</c> they get a note: ASP.NET Core turns
/// client validation on by default. No note when Program.cs already keeps it off (<c>global-asax-program</c>, ADR 0133).</item>
/// <item>A transform's <c>&lt;add xdt:Transform="SetAttributes" xdt:Locator="Match(key|name)"&gt;</c> entries become
/// that environment's overrides, for keys the base file has (XDT ignores the others). <c>Web.Release.config</c> maps to
/// <c>Production</c>, the environment ASP.NET Core runs when none is set, unless a <c>Web.Production.config</c> exists;
/// every other name is kept. A transform that does anything else to these sections is left whole, with a note.</item>
/// <item>The moved sections are cut out of <c>Web.config</c> and the transforms as text, so the rest of each file keeps
/// its formatting. Everything else in <c>Web.config</c> (<c>system.web</c>, <c>system.webServer</c>, ...) stays for the
/// recipe's later steps.</item>
/// </list>
/// <para>Notes, never with values: EntityClient (EDMX) connection strings, keys and connection strings that look like
/// secrets (recipe step 6), sections read from another file (<c>configSource</c>, <c>file</c>), and settings under a
/// <c>&lt;location&gt;</c>.</para>
/// </remarks>
public sealed partial class WebConfigToAppSettingsCodemod : IProjectCodemod
{
    private const string AppSettings = "appSettings";
    private const string ConnectionStrings = "connectionStrings";
    private const string JsonConnectionStrings = "ConnectionStrings";
    internal const string JsonProviders = "ConnectionStringProviders";
    private const string AppSettingsFile = "appsettings.json";

    private static readonly XNamespace Xdt = "http://schemas.microsoft.com/XML-Document-Transform";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentSize = 2,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Name => "webconfig-to-appsettings";

    public bool CanApply(ProjectSnapshot project) =>
        RootConfig(project) is { } path && Load(project.Files[path]) is { } root && MovableSections(root).Any();

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (RootConfig(project) is not { } configPath || Load(project.Files[configPath]) is not { } root
            || MovableSections(root).ToList() is not { Count: > 0 } sections)
        {
            return ProjectChanges.None;
        }

        var notes = new List<string>();
        if (project.Files.Keys.FirstOrDefault(k => k.Equals(AppSettingsFile, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            notes.Add($"{configPath}: left appSettings and connectionStrings in place because {existing} already exists. "
                + "Merge them by hand (recipe webconfig-to-appsettings, step 1).");
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        var configText = project.Files[configPath];
        var newline = Newline(configText);
        var moved = sections.Select(s => s.Name.LocalName).ToHashSet(StringComparer.Ordinal);
        NoteUnmovable(configPath, root, moved, notes);

        var connectionSection = sections.FirstOrDefault(s => s.Name.LocalName == ConnectionStrings);
        var connections = Read(connectionSection, "name", "connectionString");
        var providers = Providers(connectionSection);
        var settings = Read(sections.FirstOrDefault(s => s.Name.LocalName == AppSettings), "key", "value");
        // global-asax-program already kept client validation off in Program.cs (ADR 0133).
        var programKeepsValidationOff = project.Files.TryGetValue("Program.cs", out var program)
            && program.Contains("HtmlHelperOptions.ClientValidationEnabled = false", StringComparison.Ordinal);
        DropTemplateKeys(configPath, settings, notes, programKeepsValidationOff);
        DropCollisions(configPath, settings, notes);
        foreach (var (key, value) in MailSettings(root, configPath, notes).Concat(CustomErrorsSettings(root)))
        {
            if (!settings.TryGet(key, out _, out _))
            {
                settings.Set(key, value);
            }
        }

        NoteContents(configPath, connectionSection, connections, settings, notes);

        var changes = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [AppSettingsFile] = Json(connections, providers, settings, newline),
            [configPath] = Cut(configText, moved),
        };

        var environments = new List<string>();
        foreach (var (path, environment) in Transforms(project))
        {
            if (ConvertTransform(project, path, environment, moved, connections, providers, settings, notes) is not { } converted)
            {
                continue;
            }

            changes[path] = converted.Transform;
            if (converted.Json is { } json)
            {
                var target = $"appsettings.{environment}.json";
                changes[target] = json;
                environments.Add($"{target} (from {path}) when it is {environment}");
            }
        }

        if (environments.Count > 0)
        {
            notes.Add($"{configPath}: ASP.NET Core picks an environment file by ASPNETCORE_ENVIRONMENT, not by build configuration: "
                + $"{string.Join("; ", environments)}. Unset, it is Production. Set it on each server.");
        }

        return new ProjectChanges(changes, notes);
    }

    private sealed record Converted(string Transform, string? Json);

    /// <summary>Turns one transform's SetAttributes entries into an environment file, or returns null and notes why not.</summary>
    private static Converted? ConvertTransform(
        ProjectSnapshot project, string path, string environment, HashSet<string> moved,
        OrderedSettings connections, OrderedSettings providers, OrderedSettings settings, List<string> notes)
    {
        var text = project.Files[path];
        if (Load(text) is not { } root)
        {
            notes.Add($"{path}: not readable as XML; its appSettings and connectionStrings transforms were not moved.");
            return null;
        }

        var present = root.Elements().Where(e => moved.Contains(e.Name.LocalName)).ToList();
        var mail = MailOverrides(root, path, settings, notes).Concat(CustomErrorsOverrides(root, path, settings, notes)).ToList();
        if (present.Count == 0 && mail.Count == 0)
        {
            return null;
        }

        if (project.Files.Keys.Any(k => k.Equals($"appsettings.{environment}.json", StringComparison.OrdinalIgnoreCase)))
        {
            notes.Add($"{path}: appsettings.{environment}.json already exists, so its transforms were left in place. Merge them by hand.");
            return null;
        }

        var overrideConnections = new OrderedSettings();
        var overrideProviders = new OrderedSettings();
        var overrideSettings = new OrderedSettings();
        var ignored = new List<string>();
        foreach (var section in present)
        {
            var isConnections = section.Name.LocalName == ConnectionStrings;
            var (keyAttribute, valueAttribute) = isConnections ? ("name", "connectionString") : ("key", "value");
            var locator = $"Match({keyAttribute})";
            var source = isConnections ? connections : settings;
            var target = isConnections ? overrideConnections : overrideSettings;

            if (section.Attribute(Xdt + "Transform") is not null || section.Attribute(Xdt + "Locator") is not null)
            {
                return Unconvertible(path, section.Name.LocalName, notes);
            }

            foreach (var entry in section.Elements())
            {
                var transform = entry.Attribute(Xdt + "Transform")?.Value.Trim();
                var entryLocator = entry.Attribute(Xdt + "Locator")?.Value.Replace(" ", "", StringComparison.Ordinal);
                if (transform is null && entryLocator is null)
                {
                    continue; // XDT does nothing with an entry that has neither.
                }

                if (entry.Name.LocalName != "add" || transform != "SetAttributes" || entryLocator != locator
                    || entry.Attribute(keyAttribute)?.Value is not { } key)
                {
                    return Unconvertible(path, section.Name.LocalName, notes);
                }

                var value = entry.Attribute(valueAttribute)?.Value;
                var provider = isConnections ? entry.Attribute("providerName")?.Value : null;
                if (value is null && provider is null)
                {
                    continue;
                }

                if (!source.TryGet(key, out var baseKey, out var baseValue))
                {
                    ignored.Add(key);
                    continue;
                }

                if (value is not null && value != baseValue)
                {
                    target.Set(baseKey, value);
                }

                if (provider is not null && provider != (providers.TryGet(baseKey, out _, out var baseProvider) ? baseProvider : ""))
                {
                    overrideProviders.Set(baseKey, provider);
                }
            }
        }

        if (ignored.Count > 0)
        {
            notes.Add($"{path}: skipped {string.Join(", ", ignored.Distinct(StringComparer.OrdinalIgnoreCase))}: not in the moved "
                + "Web.config settings, so the transform never changed it.");
        }

        foreach (var (key, value) in mail)
        {
            overrideSettings.Set(key, value);
        }

        var json = overrideConnections.Count + overrideProviders.Count + overrideSettings.Count > 0
            ? Json(overrideConnections, overrideProviders, overrideSettings, Newline(text))
            : null;
        return new Converted(Cut(text, moved), json);
    }

    // <system.net><mailSettings>, which SmtpClient no longer reads on .NET 10, and ELMAH's <errorMail> (ADR 0191). Flat keys,
    // as the app's own settings are; the password is never moved into a settings file.
    private static readonly (string Element, string Attribute, string Key)[] MailAttributes =
    [
        ("smtp", "deliveryMethod", "Smtp:DeliveryMethod"),
        ("smtp", "from", "Smtp:From"),
        ("specifiedPickupDirectory", "pickupDirectoryLocation", "Smtp:PickupDirectoryLocation"),
        ("network", "host", "Smtp:Host"),
        ("network", "port", "Smtp:Port"),
        ("network", "enableSsl", "Smtp:EnableSsl"),
        ("network", "defaultCredentials", "Smtp:DefaultCredentials"),
        ("network", "userName", "Smtp:UserName"),
    ];

    private static readonly (string Attribute, string Key)[] ErrorMailAttributes =
    [
        ("from", "Elmah:ErrorMail:From"),
        ("to", "Elmah:ErrorMail:To"),
        ("cc", "Elmah:ErrorMail:Cc"),
        ("subject", "Elmah:ErrorMail:Subject"),
        ("async", "Elmah:ErrorMail:Async"),
        ("smtpServer", "Elmah:ErrorMail:SmtpServer"),
        ("smtpPort", "Elmah:ErrorMail:SmtpPort"),
        ("useSsl", "Elmah:ErrorMail:UseSsl"),
        ("userName", "Elmah:ErrorMail:UserName"),
    ];

    private static IEnumerable<(string Key, string Value)> MailSettings(XElement root, string path, List<string> notes)
    {
        var smtp = root.Elements().FirstOrDefault(e => e.Name.LocalName == "system.net")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "mailSettings")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "smtp");
        if (smtp is not null)
        {
            foreach (var (element, attribute, key) in MailAttributes)
            {
                var source = element == "smtp" ? smtp : smtp.Elements().FirstOrDefault(e => e.Name.LocalName == element);
                if (source?.Attribute(attribute)?.Value is { } value)
                {
                    yield return (key, value);
                }
            }

            if (smtp.Elements().Any(e => e.Name.LocalName == "network" && e.Attribute("password") is not null))
            {
                notes.Add($"{path}: <mailSettings> has an SMTP password, which was not moved to appsettings.json. Set Smtp:Password from "
                          + "user-secrets or an environment variable (ADR 0191).");
            }
        }

        var errorMail = root.Elements().FirstOrDefault(e => e.Name.LocalName == "elmah")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "errorMail");
        if (errorMail is not null)
        {
            foreach (var (attribute, key) in ErrorMailAttributes)
            {
                if (errorMail.Attribute(attribute)?.Value is { } value)
                {
                    yield return (key, value);
                }
            }

            if (errorMail.Attribute("password") is not null)
            {
                notes.Add($"{path}: ELMAH's <errorMail> has a password, which was not moved to appsettings.json. Set Elmah:ErrorMail:Password "
                          + "from user-secrets or an environment variable (ADR 0191).");
            }
        }
    }

    // <system.web><customErrors>, which ASP.NET Core doesn't read: its mode decides MVC 5's error page (ADR 0192).
    private static readonly (string Attribute, string Key)[] CustomErrorsAttributes =
    [
        ("mode", "CustomErrors:Mode"),
        ("defaultRedirect", "CustomErrors:DefaultRedirect"),
    ];

    private static XElement? CustomErrors(XElement root) =>
        root.Elements().FirstOrDefault(e => e.Name.LocalName == "system.web")?.Elements().FirstOrDefault(e => e.Name.LocalName == "customErrors");

    private static IEnumerable<(string Key, string Value)> CustomErrorsSettings(XElement root) =>
        CustomErrors(root) is { } element
            ? CustomErrorsAttributes.Where(a => element.Attribute(a.Attribute) is not null).Select(a => (a.Key, element.Attribute(a.Attribute)!.Value))
            : [];

    /// <summary>A transform's SetAttributes on <c>&lt;customErrors&gt;</c>, as setting overrides.</summary>
    private static List<(string Key, string Value)> CustomErrorsOverrides(XElement root, string path, OrderedSettings settings, List<string> notes)
    {
        if (CustomErrors(root) is not { } element || element.Attribute(Xdt + "Transform")?.Value.Trim() is not { } transform)
        {
            return [];
        }

        if (transform != "SetAttributes" || element.Attribute(Xdt + "Locator") is not null)
        {
            notes.Add($"{path}: its <customErrors> transform is not a plain SetAttributes, so it was not moved; set CustomErrors:Mode for that "
                      + "environment by hand (ADR 0192).");
            return [];
        }

        return [.. CustomErrorsAttributes
            .Where(a => element.Attribute(a.Attribute) is not null
                        && !(settings.TryGet(a.Key, out _, out var baseValue) && baseValue == element.Attribute(a.Attribute)!.Value))
            .Select(a => (a.Key, element.Attribute(a.Attribute)!.Value))];
    }

    /// <summary>A transform's SetAttributes on <c>&lt;smtp&gt;</c> or its <c>&lt;network&gt;</c>, as setting overrides.</summary>
    private static List<(string Key, string Value)> MailOverrides(XElement root, string path, OrderedSettings settings, List<string> notes)
    {
        var overrides = new List<(string Key, string Value)>();
        var smtp = root.Elements().FirstOrDefault(e => e.Name.LocalName == "system.net")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "mailSettings")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "smtp");
        if (smtp is null)
        {
            return overrides;
        }

        foreach (var element in new[] { smtp }.Concat(smtp.Elements()))
        {
            var transform = element.Attribute(Xdt + "Transform")?.Value.Trim();
            if (transform is null)
            {
                continue;
            }

            if (transform != "SetAttributes" || element.Attribute(Xdt + "Locator") is not null)
            {
                notes.Add($"{path}: its <mailSettings> transform is not a plain SetAttributes, so it was not moved; set the Smtp settings "
                          + "of that environment by hand (ADR 0191).");
                return [];
            }

            foreach (var (name, attribute, key) in MailAttributes.Where(m => m.Element == element.Name.LocalName))
            {
                if (element.Attribute(attribute)?.Value is { } value
                    && !(settings.TryGet(key, out _, out var baseValue) && baseValue == value))
                {
                    overrides.Add((key, value));
                }
            }
        }

        return overrides;
    }

    private static Converted? Unconvertible(string path, string section, List<string> notes)
    {
        notes.Add($"{path}: its {section} transform is not only SetAttributes with Match(key/name), so the file was left "
            + "as it is. Write its environment file by hand.");
        return null;
    }

    /// <summary>Root <c>Web.X.config</c> files and the environment each one becomes.</summary>
    internal static IEnumerable<(string Path, string Environment)> Transforms(ProjectSnapshot project)
    {
        var names = project.Files.Keys
            .Select(k => (Path: k, Match: TransformName().Match(k)))
            .Where(t => t.Match.Success)
            .Select(t => (t.Path, Name: t.Match.Groups["name"].Value))
            .OrderBy(t => t.Path, StringComparer.Ordinal)
            .ToList();
        var hasProduction = names.Any(n => n.Name.Equals("Production", StringComparison.OrdinalIgnoreCase));
        return names.Select(n => (n.Path,
            n.Name.Equals("Release", StringComparison.OrdinalIgnoreCase) && !hasProduction ? "Production" : n.Name));
    }

    private static string? RootConfig(ProjectSnapshot project) =>
        project.Files.Keys.FirstOrDefault(k => k.Equals("web.config", StringComparison.OrdinalIgnoreCase))
        // A test project's App.config, which the code under test read on .NET Framework (ADR 0237).
        ?? (TestPackage().IsMatch(project.ProjectText)
            ? project.Files.Keys.FirstOrDefault(k => k.Equals("app.config", StringComparison.OrdinalIgnoreCase))
            : null);

    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""(Microsoft\.NET\.Test\.Sdk|xunit[^""]*|NUnit[^""]*|MSTest[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex TestPackage();

    /// <summary>Top-level settings sections whose entries are in this file (not in a <c>configSource</c> or <c>file</c>).</summary>
    private static IEnumerable<XElement> MovableSections(XElement root) =>
        root.Elements().Where(e => e.Name.LocalName is AppSettings or ConnectionStrings
            && e.Attribute("configSource") is null && e.Attribute("file") is null);

    private static void NoteUnmovable(string path, XElement root, HashSet<string> moved, List<string> notes)
    {
        foreach (var section in root.Elements().Where(e => e.Name.LocalName is AppSettings or ConnectionStrings && !moved.Contains(e.Name.LocalName)))
        {
            notes.Add($"{path}: {section.Name.LocalName} is read from another file ({(section.Attribute("configSource") ?? section.Attribute("file"))!.Name}); "
                + "left in place. Move that file's entries by hand.");
        }

        if (root.Elements().Where(e => e.Name.LocalName == "location")
                .Any(l => l.Elements().Any(e => e.Name.LocalName is AppSettings or ConnectionStrings)))
        {
            notes.Add($"{path}: a <location> holds settings for one path. ASP.NET Core has no per-path configuration; "
                + "left in place for a hand step.");
        }
    }

    /// <summary>
    /// The connection strings' <c>providerName</c>s, for those that set one: unset, <c>ConnectionStringSettings.ProviderName</c>
    /// read <c>""</c>, as <c>ConfiguredConnectionString</c> does (ADR 0235).
    /// </summary>
    private static OrderedSettings Providers(XElement? section)
    {
        var result = new OrderedSettings();
        foreach (var (key, value) in Read(section, "name", "providerName").Pairs.Where(p => p.Value.Length > 0))
        {
            result.Set(key, value);
        }

        return result;
    }

    private static OrderedSettings Read(XElement? section, string keyAttribute, string valueAttribute)
    {
        var result = new OrderedSettings();
        foreach (var entry in section?.Elements() ?? [])
        {
            var key = entry.Attribute(keyAttribute)?.Value;
            switch (entry.Name.LocalName)
            {
                case "clear":
                    result.Clear();
                    break;
                case "remove" when key is not null:
                    result.Remove(key);
                    break;
                case "add" when key is not null:
                    result.Set(key, entry.Attribute(valueAttribute)?.Value ?? "");
                    break;
            }
        }

        return result;
    }

    private static void DropTemplateKeys(string path, OrderedSettings settings, List<string> notes, bool programKeepsValidationOff)
    {
        foreach (var key in settings.Keys.Where(k => k.StartsWith("webpages:", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            settings.Remove(key);
        }

        var off = new List<string>();
        foreach (var key in new[] { "ClientValidationEnabled", "UnobtrusiveJavaScriptEnabled" })
        {
            if (!settings.TryGet(key, out var actual, out var value))
            {
                continue;
            }

            settings.Remove(key);
            if (!value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                off.Add($"{actual} was {value.Trim()}");
            }
        }

        if (off.Count > 0 && !programKeepsValidationOff)
        {
            notes.Add($"{path}: {string.Join(", ", off)}. ASP.NET Core validates on the client by default; "
                + "to keep it off, set HtmlHelperOptions.ClientValidationEnabled = false in Program.cs.");
        }
    }

    /// <summary>An app setting under <c>ConnectionStrings</c> would collide with the moved connection strings.</summary>
    private static void DropCollisions(string path, OrderedSettings settings, List<string> notes)
    {
        foreach (var key in settings.Keys.Where(k => new[] { JsonConnectionStrings, JsonProviders }.Any(s => k.Equals(s, StringComparison.OrdinalIgnoreCase)
                     || k.StartsWith(s + ":", StringComparison.OrdinalIgnoreCase))).ToList())
        {
            settings.Remove(key);
            notes.Add($"{path}: app setting {key} was not moved: it would collide with the connection strings. Rename it and move it by hand.");
        }
    }

    private static void NoteContents(string path, XElement? section, OrderedSettings connections, OrderedSettings settings, List<string> notes)
    {
        var entityClient = (section?.Elements() ?? [])
            .Where(e => e.Name.LocalName == "add")
            .Where(e => e.Attribute("providerName")?.Value.Trim() == "System.Data.EntityClient")
            .Select(e => e.Attribute("name")?.Value)
            .OfType<string>()
            .Where(n => connections.TryGet(n, out _, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (entityClient.Count > 0)
        {
            notes.Add($"{path}: moved EntityClient (EDMX) connection string(s) {string.Join(", ", entityClient)} as they are. "
                + "They still name System.Data.SqlClient as the provider (ADR 0043, #77).");
        }

        var secrets = connections.Pairs.Where(p => SecretConnection().IsMatch(p.Value)).Select(p => $"connection string {p.Key}")
            .Concat(settings.Pairs.Where(p => p.Value.Trim().Length > 0 && SecretKey().IsMatch(p.Key)).Select(p => p.Key))
            .ToList();
        if (secrets.Count > 0)
        {
            notes.Add($"{path}: {string.Join(", ", secrets)} may hold a secret, now in appsettings.json. Move it to user-secrets "
                + "or an environment variable and remove it from the file (recipe webconfig-to-appsettings, step 6).");
        }
    }

    private static string Json(OrderedSettings connections, OrderedSettings providers, OrderedSettings settings, string newline)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions with { NewLine = newline }))
        {
            writer.WriteStartObject();
            if (connections.Count > 0)
            {
                writer.WriteStartObject(JsonConnectionStrings);
                foreach (var (key, value) in connections.Pairs)
                {
                    writer.WriteString(key, value);
                }

                writer.WriteEndObject();
            }

            if (providers.Count > 0)
            {
                writer.WriteStartObject(JsonProviders);
                foreach (var (key, value) in providers.Pairs)
                {
                    writer.WriteString(key, value);
                }

                writer.WriteEndObject();
            }

            foreach (var (key, value) in settings.Pairs)
            {
                writer.WriteString(key, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray()) + newline;
    }

    /// <summary>Removes the named top-level sections from the text, with their lines when they stand alone on them.</summary>
    private static string Cut(string text, HashSet<string> names)
    {
        var spans = TopLevelSpans(text, names);
        var builder = new StringBuilder(text);
        foreach (var (start, end) in spans.OrderByDescending(s => s.Start))
        {
            var from = start;
            while (from > 0 && text[from - 1] is ' ' or '\t')
            {
                from--;
            }

            var to = end;
            while (to < text.Length && text[to] is ' ' or '\t')
            {
                to++;
            }

            var ownLines = (from == 0 || text[from - 1] == '\n') && (to == text.Length || text[to] is '\r' or '\n');
            if (ownLines)
            {
                to += to < text.Length && text[to] == '\r' ? 1 : 0;
                to += to < text.Length && text[to] == '\n' ? 1 : 0;
            }
            else
            {
                (from, to) = (start, end);
            }

            builder.Remove(from, to - from);
        }

        return builder.ToString();
    }

    /// <summary>Character spans (start of <c>&lt;</c> to after <c>&gt;</c>) of the root's child elements with these names.</summary>
    private static List<(int Start, int End)> TopLevelSpans(string text, HashSet<string> names)
    {
        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                lineStarts.Add(i + 1);
            }
        }

        // XmlReader counts a leading byte order mark as no column, so offsets are shifted past it.
        var bom = text.StartsWith('﻿') ? 1 : 0;
        int Offset(IXmlLineInfo info) => lineStarts[info.LineNumber - 1] + info.LinePosition - 1 + (info.LineNumber == 1 ? bom : 0);

        var spans = new List<(int, int)>();
        using var reader = XmlReader.Create(new StringReader(text[bom..]), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
        var info = (IXmlLineInfo)reader;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1 || !names.Contains(reader.LocalName))
            {
                continue;
            }

            var start = Offset(info) - 1;
            if (reader.IsEmptyElement)
            {
                spans.Add((start, TagEnd(text, start)));
                continue;
            }

            var depth = reader.Depth;
            while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth))
            {
            }

            spans.Add((start, TagEnd(text, Offset(info) - 2)));
        }

        return spans;
    }

    /// <summary>The index just past the <c>&gt;</c> that closes the tag starting at <paramref name="start"/>, skipping quoted values.</summary>
    private static int TagEnd(string text, int start)
    {
        var quote = '\0';
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    private static string Newline(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static XElement? Load(string text)
    {
        try
        {
            return XDocument.Parse(text.TrimStart('﻿')).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>Settings in the order they were first added, keyed case-insensitively as <c>ConfigurationManager</c> and <c>IConfiguration</c> do.</summary>
    private sealed class OrderedSettings
    {
        private readonly List<string> _order = [];
        private readonly Dictionary<string, (string Key, string Value)> _values = new(StringComparer.OrdinalIgnoreCase);

        public int Count => _order.Count;

        public IReadOnlyList<string> Keys => _order;

        public IEnumerable<(string Key, string Value)> Pairs => _order.Select(k => _values[k]);

        public void Set(string key, string value)
        {
            if (_values.TryGetValue(key, out var old))
            {
                _values[key] = (old.Key, value);
                return;
            }

            _order.Add(key);
            _values[key] = (key, value);
        }

        public bool TryGet(string key, out string actualKey, out string value)
        {
            var found = _values.TryGetValue(key, out var pair);
            (actualKey, value) = found ? pair : ("", "");
            return found;
        }

        public void Remove(string key)
        {
            if (_values.Remove(key))
            {
                _order.RemoveAll(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            }
        }

        public void Clear()
        {
            _order.Clear();
            _values.Clear();
        }
    }

    [GeneratedRegex(@"^web\.(?<name>[^./]+)\.config$", RegexOptions.IgnoreCase)]
    private static partial Regex TransformName();

    /// <summary>A connection string that carries a password or an account key.</summary>
    [GeneratedRegex(@"(?:^|;)\s*(?:password|pwd|accountkey|sharedaccesskey)\s*=", RegexOptions.IgnoreCase)]
    private static partial Regex SecretConnection();

    /// <summary>A key whose last segment names a secret: <c>Smtp:Password</c>, <c>Auth.ClientSecret</c>, <c>Maps.ApiKey</c>.</summary>
    [GeneratedRegex(@"(?:password|pwd|secret|apikey|accesskey|accountkey|token)$", RegexOptions.IgnoreCase)]
    private static partial Regex SecretKey();
}
