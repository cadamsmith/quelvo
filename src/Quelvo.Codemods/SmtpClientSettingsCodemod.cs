using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// A plain <c>new SmtpClient()</c> gets the app's mail settings again (ADR 0191). On .NET Framework it read
/// <c>&lt;system.net&gt;&lt;mailSettings&gt;</c> from Web.config; .NET 10's reads no config file, so it has no server and
/// every send fails. <c>webconfig-to-appsettings</c> moves those settings to <c>Smtp:*</c>.
/// </summary>
/// <remarks>
/// <para>Each <c>new SmtpClient()</c> with no arguments and no initializer becomes <c>MailSettings.NewClient()</c>, a class
/// written into the project that builds the client from <c>Smtp:DeliveryMethod</c>, <c>PickupDirectoryLocation</c>,
/// <c>Host</c>, <c>Port</c>, <c>EnableSsl</c>, <c>DefaultCredentials</c>, <c>UserName</c> and <c>Password</c>, through the
/// project's <c>CurrentConfiguration</c> holder (written when it has none; <c>configuration-holder-setup</c> sets it up).
/// Microsoft calls <c>SmtpClient</c> not recommended for new code; keeping it is the owner's choice, for the same mail as
/// before.</para>
/// <para>Left: a client given a host or an initializer (the code sets its own), and a project with another type named
/// <c>MailSettings</c> or <c>CurrentConfiguration</c>, with a note. A <c>MailMessage</c> without a From used
/// <c>&lt;smtp from&gt;</c>, which no client fills in now: noted when the project builds one without arguments.</para>
/// </remarks>
public sealed class SmtpClientSettingsCodemod : IProjectCodemod
{
    private const string Settings = "MailSettings";

    public string Name => "smtp-client-settings";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("SmtpClient()", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => IsSource(f.Key) && f.Value.Length > 0)
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var creations = sources.Select(s => (s.Path, s.Content, s.Root, Sites: s.Root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                .Where(IsPlainClient).ToList()))
            .Where(s => s.Sites.Count > 0)
            .ToList();
        if (creations.Count == 0)
        {
            return ProjectChanges.None;
        }

        var notes = new List<string>();
        if (sources.Any(s => s.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => t.Identifier.ValueText == Settings)))
        {
            notes.Add($"{project.ProjectFile}: the project has its own type named {Settings}, so new SmtpClient() was left. It has no server on "
                      + ".NET 10: give it the Smtp settings (ADR 0191).");
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        var newline = ConstructorInjection.NewlineOf(creations[0].Content);
        var (holder, newHolder, problem) = ConfigurationStaticAccessorCodemod.EnsureHolder(project, sources.Select(s => s.Root), newline,
            "Mail settings and static code read configuration through it (ADR 0165, ADR 0191)");
        if (holder is null)
        {
            notes.Add($"{project.ProjectFile}: {problem}, so new SmtpClient() was left. It has no server on .NET 10: give it the Smtp settings (ADR 0191).");
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (newHolder is { } file)
        {
            files[file.Key] = file.Value;
        }

        files[ConfigurationStaticAccessorCodemod.Folder(project) + Settings + ".cs"] = SettingsText(rootNamespace, holder, newline);
        foreach (var (path, content, _, sites) in creations)
        {
            files[path] = ConstructorInjection.ApplyEdits(content, sites.Select(s => (s.Span, $"global::{rootNamespace}.{Settings}.NewClient()")));
            notes.Add($"{path}: {sites.Count} new SmtpClient() now take the Smtp settings Web.config's <mailSettings> gave them (ADR 0191).");
        }

        if (sources.Any(s => s.Root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
                .Any(o => TypeName(o.Type) == "MailMessage" && (o.ArgumentList is null || o.ArgumentList.Arguments.Count == 0))))
        {
            notes.Add($"{project.ProjectFile}: a MailMessage built without a From took <smtp from> when it was sent; nothing fills it in on "
                      + $".NET 10. Set From where it is built, from {Settings}.From (ADR 0191).");
        }

        return new ProjectChanges(files, notes);
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlainClient(ObjectCreationExpressionSyntax creation) =>
        TypeName(creation.Type) == "SmtpClient" && creation.Initializer is null
        && (creation.ArgumentList is null || creation.ArgumentList.Arguments.Count == 0);

    private static string TypeName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };

    private static string SettingsText(string rootNamespace, string holder, string newline)
    {
        string[] lines =
        [
            "using System;",
            "using System.Globalization;",
            "using System.Net;",
            "using System.Net.Mail;",
            "using Microsoft.Extensions.Configuration;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            "    /// Was &lt;system.net&gt;&lt;mailSettings&gt; in Web.config, which SmtpClient read on its own (ADR 0191). .NET 10's",
            "    /// SmtpClient reads no config file, so a plain new SmtpClient() has no server: this gives it the app's Smtp settings.",
            "    /// </summary>",
            $"    public static class {Settings}",
            "    {",
            "        /// <summary>The From address &lt;smtp from&gt; gave a message that set none.</summary>",
            "        public static string From",
            "        {",
            $"            get {{ return {holder}.Value[\"Smtp:From\"]; }}",
            "        }",
            "",
            "        public static SmtpClient NewClient()",
            "        {",
            $"            var smtp = {holder}.Value.GetSection(\"Smtp\");",
            "            var client = new SmtpClient();",
            "            var method = smtp[\"DeliveryMethod\"];",
            "            if (!string.IsNullOrEmpty(method))",
            "            {",
            "                client.DeliveryMethod = (SmtpDeliveryMethod)Enum.Parse(typeof(SmtpDeliveryMethod), method, true);",
            "            }",
            "",
            "            var pickup = smtp[\"PickupDirectoryLocation\"];",
            "            if (!string.IsNullOrEmpty(pickup))",
            "            {",
            "                client.PickupDirectoryLocation = pickup;",
            "            }",
            "",
            "            var host = smtp[\"Host\"];",
            "            if (!string.IsNullOrEmpty(host))",
            "            {",
            "                client.Host = host;",
            "            }",
            "",
            "            var port = smtp[\"Port\"];",
            "            if (!string.IsNullOrEmpty(port))",
            "            {",
            "                client.Port = int.Parse(port, CultureInfo.InvariantCulture);",
            "            }",
            "",
            "            var ssl = smtp[\"EnableSsl\"];",
            "            if (!string.IsNullOrEmpty(ssl))",
            "            {",
            "                client.EnableSsl = bool.Parse(ssl);",
            "            }",
            "",
            "            var defaults = smtp[\"DefaultCredentials\"];",
            "            var user = smtp[\"UserName\"];",
            "            if (!string.IsNullOrEmpty(defaults) && bool.Parse(defaults))",
            "            {",
            "                client.UseDefaultCredentials = true;",
            "            }",
            "            else if (!string.IsNullOrEmpty(user))",
            "            {",
            "                client.Credentials = new NetworkCredential(user, smtp[\"Password\"]);",
            "            }",
            "",
            "            return client;",
            "        }",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }
}
