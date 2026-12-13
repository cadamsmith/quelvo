namespace Quelvo.Codemods.Tests;

public class SmtpClientSettingsCodemodTests
{
    private readonly SmtpClientSettingsCodemod _codemod = new();

    private const string Sender = """
        using System.Net.Mail;

        namespace Harbour.Web.Mail
        {
            public class Sender
            {
                public void Send(MailMessage message)
                {
                    using (var smtp = new SmtpClient())
                    {
                        smtp.Send(message);
                    }
                }
            }
        }
        """;

    private static ProjectSnapshot Project(params (string Path, string Text)[] files)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal) { ["Harbour.Web.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />" };
        foreach (var (path, text) in files)
        {
            all[path] = text;
        }

        return new ProjectSnapshot("Harbour.Web.csproj", all);
    }

    private static Dictionary<string, string> Applied(ProjectSnapshot project, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(project.Files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            result[path] = text!;
        }

        return result;
    }

    [Fact]
    public void A_plain_SmtpClient_gets_the_apps_Smtp_settings()
    {
        var changes = _codemod.Apply(Project(("Mail/Sender.cs", Sender)));

        changes.Files["Mail/Sender.cs"].ShouldBe(Sender.Replace("new SmtpClient()", "global::Harbour.Web.MailSettings.NewClient()", StringComparison.Ordinal));
        var settings = changes.Files["MailSettings.cs"].ShouldNotBeNull();
        settings.ShouldContain("namespace Harbour.Web");
        settings.ShouldContain("var smtp = global::Harbour.Web.CurrentConfiguration.Value.GetSection(\"Smtp\");");
        settings.ShouldContain("client.Host = host;");
        settings.ShouldContain("client.Credentials = new NetworkCredential(user, smtp[\"Password\"]);");
        changes.Files["CurrentConfiguration.cs"].ShouldNotBeNull().ShouldContain("public static class CurrentConfiguration");
    }

    [Fact]
    public void Uses_the_holder_the_project_already_has()
    {
        var holder = "namespace Harbour.Web.Settings { public static class CurrentConfiguration { public static void Configure(object value) { } } }";

        var changes = _codemod.Apply(Project(("Mail/Sender.cs", Sender), ("Settings/CurrentConfiguration.cs", holder)));

        changes.Files.Keys.ShouldNotContain("CurrentConfiguration.cs");
        changes.Files["MailSettings.cs"].ShouldNotBeNull().ShouldContain("global::Harbour.Web.Settings.CurrentConfiguration.Value");
    }

    [Fact]
    public void Is_idempotent()
    {
        var project = Project(("Mail/Sender.cs", Sender));
        var once = project with { Files = Applied(project, _codemod.Apply(project)) };

        _codemod.Apply(once).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Notes_a_MailMessage_built_without_a_From()
    {
        var code = Sender.Replace("public void Send(MailMessage message)", "public MailMessage Make() => new MailMessage();\n        public void Send(MailMessage message)", StringComparison.Ordinal);

        _codemod.Apply(Project(("Mail/Sender.cs", code))).Notes.ShouldContain(n => n.Contains("MailMessage built without a From", StringComparison.Ordinal));
    }

    [Theory]
    // The code gives the client its own server.
    [InlineData("new SmtpClient(\"smtp.harbour.example\")")]
    [InlineData("new SmtpClient { Host = \"smtp.harbour.example\" }")]
    [InlineData("new SmtpClient(\"smtp.harbour.example\", 25)")]
    public void Leaves_a_client_given_its_own_server(string creation)
    {
        _codemod.Apply(Project(("Mail/Sender.cs", Sender.Replace("new SmtpClient()", creation, StringComparison.Ordinal)))).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_project_with_its_own_MailSettings_with_a_note()
    {
        var changes = _codemod.Apply(Project(("Mail/Sender.cs", Sender), ("MailSettings.cs", "namespace Harbour.Web { public class MailSettings { } }")));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("its own type named MailSettings");
    }
}
