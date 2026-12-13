namespace Quelvo.Codemods.Tests;

public class WebConfigToAppSettingsCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "WebConfigToAppSettings");

    private readonly WebConfigToAppSettingsCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(IReadOnlyDictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            if (text is null)
            {
                result.Remove(path);
            }
            else
            {
                result[path] = text;
            }
        }

        return result;
    }

    private static ProjectSnapshot Project(params (string Path, string Text)[] files) =>
        new("App.csproj", new Dictionary<string, string>(files.Select(f => KeyValuePair.Create(f.Path, f.Text)), StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
        });

    private static string Config(string sections) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
        {sections}
          <system.web />
        </configuration>
        """;

    private static string Transform(string sections) => $"""
        <?xml version="1.0"?>
        <configuration xmlns:xdt="http://schemas.microsoft.com/XML-Document-Transform">
        {sections}
        </configuration>
        """;

    private const string Remaining = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<configuration>\n  <system.web />\n</configuration>";

    // customErrors (ADR 0192)

    [Fact]
    public void Moves_customErrors_mode_and_a_transforms_override()
    {
        var config = """
              <appSettings><add key="Harbour:Name" value="Harbour" /></appSettings>
              <system.web><customErrors mode="RemoteOnly" defaultRedirect="~/Oops" /></system.web>
            """;
        var production = Transform("""
              <system.web>
                <customErrors mode="On" xdt:Transform="SetAttributes" />
              </system.web>
            """);

        var changes = _codemod.Apply(Project(("Web.config", Config(config)), ("Web.Production.config", production)));

        var json = changes.Files["appsettings.json"].ShouldNotBeNull();
        json.ShouldContain("\"CustomErrors:Mode\": \"RemoteOnly\"");
        json.ShouldContain("\"CustomErrors:DefaultRedirect\": \"~/Oops\"");
        changes.Files["appsettings.Production.json"].ShouldNotBeNull().ShouldContain("\"CustomErrors:Mode\": \"On\"");
    }

    // Mail (ADR 0191)

    private const string Mail = """
          <appSettings><add key="Harbour:Name" value="Harbour" /></appSettings>
          <system.net>
            <mailSettings>
              <smtp deliveryMethod="Network" from="noreply@harbour.example">
                <network host="localhost" port="25" userName="mailer" password="local-only" />
              </smtp>
            </mailSettings>
          </system.net>
          <elmah>
            <errorMail from="noreply@harbour.example" to="ops@harbour.example" subject="Harbour error" async="true" />
          </elmah>
        """;

    [Fact]
    public void Moves_mail_settings_and_ELMAHs_error_mail_but_not_the_password()
    {
        var changes = _codemod.Apply(Project(("Web.config", Config(Mail))));

        var json = changes.Files["appsettings.json"].ShouldNotBeNull();
        json.ShouldContain("\"Smtp:DeliveryMethod\": \"Network\"");
        json.ShouldContain("\"Smtp:From\": \"noreply@harbour.example\"");
        json.ShouldContain("\"Smtp:Host\": \"localhost\"");
        json.ShouldContain("\"Smtp:Port\": \"25\"");
        json.ShouldContain("\"Smtp:UserName\": \"mailer\"");
        json.ShouldContain("\"Elmah:ErrorMail:To\": \"ops@harbour.example\"");
        json.ShouldContain("\"Elmah:ErrorMail:Subject\": \"Harbour error\"");
        json.ShouldContain("\"Elmah:ErrorMail:Async\": \"true\"");
        json.ShouldNotContain("local-only");
        changes.Notes.ShouldContain(n => n.Contains("Set Smtp:Password from user-secrets", StringComparison.Ordinal));
    }

    [Fact]
    public void A_transform_that_sets_the_SMTP_host_becomes_an_environment_override()
    {
        var release = Transform("""
              <system.net>
                <mailSettings>
                  <smtp>
                    <network host="smtp.harbour.example" xdt:Transform="SetAttributes" />
                  </smtp>
                </mailSettings>
              </system.net>
            """);

        var changes = _codemod.Apply(Project(("Web.config", Config(Mail)), ("Web.Release.config", release)));

        // Release with no Production transform is the Production environment.
        var json = changes.Files["appsettings.Production.json"].ShouldNotBeNull();
        json.ShouldContain("\"Smtp:Host\": \"smtp.harbour.example\"");
        json.ShouldNotContain("Smtp:Port");
    }

    [Fact]
    public void A_mail_transform_that_is_not_SetAttributes_is_left_with_a_note()
    {
        var release = Transform("""
              <system.net>
                <mailSettings>
                  <smtp xdt:Transform="Replace" deliveryMethod="Network" />
                </mailSettings>
              </system.net>
            """);

        var changes = _codemod.Apply(Project(("Web.config", Config(Mail)), ("Web.Release.config", release)));

        changes.Files.Keys.ShouldNotContain("appsettings.Production.json");
        changes.Notes.ShouldContain(n => n.Contains("<mailSettings> transform is not a plain SetAttributes", StringComparison.Ordinal));
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot("Thistle.Orders.Web.csproj", before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.Count.ShouldBe(4);
        changes.Notes[0].ShouldStartWith("Web.config: moved EntityClient (EDMX) connection string(s) ReportingEntities as they are");
        changes.Notes[1].ShouldStartWith("Web.config: Maps.ApiKey may hold a secret");
        changes.Notes[1].ShouldNotContain("placeholder-not-a-key");
        changes.Notes[2].ShouldStartWith("Web.Staging.config: skipped Orders:Retired");
        changes.Notes[3].ShouldContain("appsettings.Production.json (from Web.Release.config) when it is Production; "
            + "appsettings.Staging.json (from Web.Staging.config) when it is Staging");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot("Thistle.Orders.Web.csproj", before)));
        var snapshot = new ProjectSnapshot("Thistle.Orders.Web.csproj", once);
        _codemod.CanApply(snapshot).ShouldBeFalse();
        _codemod.Apply(snapshot).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Keeps_every_value_a_string_and_applies_clear_remove_and_later_adds()
    {
        var project = Project(("Web.config", Config("""
              <appSettings>
                <add key="Old" value="1" />
                <clear />
                <add key="Flag" value="false" />
                <add key="Gone" value="x" />
                <add key="Size" value="1.50" />
                <remove key="gone" />
                <add key="flag" value="true" />
                <add key="Path" value="C:\data\in" />
              </appSettings>
            """)));

        var changes = _codemod.Apply(project);

        changes.Files["appsettings.json"].ShouldBe("{\n  \"Flag\": \"true\",\n  \"Size\": \"1.50\",\n  \"Path\": \"C:\\\\data\\\\in\"\n}\n");
        changes.Files["Web.config"].ShouldBe(Remaining);
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Writes_crlf_when_the_config_has_crlf_and_reads_a_byte_order_mark()
    {
        var config = "\uFEFF" + Config("""
              <connectionStrings>
                <add name="Db" connectionString="Server=db.example" />
              </connectionStrings>
            """).ReplaceLineEndings("\r\n");

        var changes = _codemod.Apply(Project(("Web.config", config)));

        changes.Files["appsettings.json"].ShouldBe("{\r\n  \"ConnectionStrings\": {\r\n    \"Db\": \"Server=db.example\"\r\n  }\r\n}\r\n");
        changes.Files["Web.config"].ShouldBe("\uFEFF" + Remaining.ReplaceLineEndings("\r\n"));
    }

    [Fact]
    public void Cuts_sections_that_share_a_line_and_self_closing_ones()
    {
        var config = "<configuration><appSettings><add key=\"A\" value=\"a>b\" /></appSettings><connectionStrings /><system.web /></configuration>";

        var changes = _codemod.Apply(Project(("Web.config", config)));

        changes.Files["Web.config"].ShouldBe("<configuration><system.web /></configuration>");
        changes.Files["appsettings.json"].ShouldBe("{\n  \"A\": \"a>b\"\n}\n");
    }

    [Fact]
    public void Reads_a_config_with_the_old_default_namespace()
    {
        var config = "<configuration xmlns=\"http://schemas.microsoft.com/.NetConfiguration/v2.0\">\n  <appSettings>\n    <add key=\"A\" value=\"1\" />\n  </appSettings>\n</configuration>";

        var changes = _codemod.Apply(Project(("Web.config", config)));

        changes.Files["appsettings.json"].ShouldBe("{\n  \"A\": \"1\"\n}\n");
        changes.Files["Web.config"].ShouldBe("<configuration xmlns=\"http://schemas.microsoft.com/.NetConfiguration/v2.0\">\n</configuration>");
    }

    [Theory]
    [InlineData("false")]
    [InlineData("False ")]
    public void Notes_client_validation_turned_off(string value)
    {
        var project = Project(("Web.config", Config($"""
              <appSettings>
                <add key="ClientValidationEnabled" value="{value}" />
              </appSettings>
            """)));

        var changes = _codemod.Apply(project);

        changes.Files["appsettings.json"].ShouldBe("{}\n");
        changes.Notes.ShouldHaveSingleItem().ShouldContain("HtmlHelperOptions.ClientValidationEnabled = false");
    }

    [Fact]
    public void Does_not_note_client_validation_that_Program_cs_already_keeps_off()
    {
        // ADR 0133: global-asax-program wrote it into Program.cs.
        var project = Project(
            ("Web.config", Config("""
                  <appSettings>
                    <add key="ClientValidationEnabled" value="false" />
                  </appSettings>
                """)),
            ("Program.cs", "options.HtmlHelperOptions.ClientValidationEnabled = false;\n"));

        _codemod.Apply(project).Notes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("<add key=\"Smtp:Password\" value=\"x\" />", "Smtp:Password")]
    [InlineData("<add key=\"Auth.ClientSecret\" value=\"x\" />", "Auth.ClientSecret")]
    [InlineData("<add key=\"ConnectionStrings:Other\" value=\"x\" />", "would collide")]
    public void Notes_secrets_and_collisions_without_their_values(string entry, string expected)
    {
        var changes = _codemod.Apply(Project(("Web.config", Config($"  <appSettings>{entry}</appSettings>"))));
        changes.Notes.ShouldHaveSingleItem().ShouldContain(expected);
        changes.Notes[0].ShouldNotContain("\"x\"");
    }

    [Theory]
    [InlineData("Server=db.example;User Id=app;Password=x")]
    [InlineData("DefaultEndpointsProtocol=https;AccountName=a;AccountKey=x")]
    public void Notes_connection_strings_with_a_password_or_key(string connection)
    {
        var changes = _codemod.Apply(Project(("Web.config", Config(
            $"  <connectionStrings><add name=\"Db\" connectionString=\"{connection}\" /></connectionStrings>"))));
        changes.Notes.ShouldHaveSingleItem().ShouldContain("connection string Db may hold a secret");
    }

    [Fact]
    public void Says_nothing_about_ordinary_keys_that_mention_passwords()
    {
        var changes = _codemod.Apply(Project(("Web.config", Config(
            "  <appSettings><add key=\"Gallery.DeprecatePasswordLogins\" value=\"true\" /><add key=\"Smtp:Password\" value=\"\" /></appSettings>"))));
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Maps_release_to_production_only_without_a_production_transform()
    {
        var setting = """
              <appSettings>
                <add key="Env" value="Local" />
              </appSettings>
            """;
        string Override(string value) => Transform($"""
              <appSettings>
                <add key="Env" value="{value}" xdt:Transform="SetAttributes" xdt:Locator="Match(key)" />
              </appSettings>
            """);

        var changes = _codemod.Apply(Project(
            ("Web.config", Config(setting)),
            ("Web.Release.config", Override("Release")),
            ("Web.Production.config", Override("Production")),
            ("Web.Debug.config", Override("Debug"))));

        changes.Files.Keys.Order(StringComparer.Ordinal).ShouldBe([
            "Web.Debug.config", "Web.Production.config", "Web.Release.config", "Web.config",
            "appsettings.Debug.json", "appsettings.Production.json", "appsettings.Release.json", "appsettings.json"]);
        changes.Files["appsettings.Release.json"].ShouldBe("{\n  \"Env\": \"Release\"\n}\n");
        changes.Files["appsettings.Production.json"].ShouldBe("{\n  \"Env\": \"Production\"\n}\n");
        changes.Files["appsettings.Debug.json"].ShouldBe("{\n  \"Env\": \"Debug\"\n}\n");
    }

    [Fact]
    public void Writes_overrides_under_the_base_key_spelling()
    {
        var changes = _codemod.Apply(Project(
            ("Web.config", Config("  <connectionStrings><add name=\"OrdersDb\" connectionString=\"a\" /></connectionStrings>")),
            ("Web.Release.config", Transform(
                "  <connectionStrings><add name=\"ordersdb\" connectionString=\"b\" xdt:Transform=\"SetAttributes\" xdt:Locator=\"Match(name)\" /></connectionStrings>"))));

        changes.Files["appsettings.Production.json"].ShouldBe("{\n  \"ConnectionStrings\": {\n    \"OrdersDb\": \"b\"\n  }\n}\n");
    }

    [Fact]
    public void Moves_the_provider_names_that_are_set_and_a_transforms_change_to_one()
    {
        var changes = _codemod.Apply(Project(
            ("Web.config", Config(
                "  <connectionStrings><add name=\"Git\" connectionString=\"a\" providerName=\"System.Data.SQLite\" /><add name=\"Plain\" connectionString=\"p\" /></connectionStrings>")),
            ("Web.Release.config", Transform(
                "  <connectionStrings><add name=\"git\" providerName=\"System.Data.SqlClient\" xdt:Transform=\"SetAttributes\" xdt:Locator=\"Match(name)\" /></connectionStrings>"))));

        changes.Files["appsettings.json"].ShouldBe(
            "{\n  \"ConnectionStrings\": {\n    \"Git\": \"a\",\n    \"Plain\": \"p\"\n  },\n  \"ConnectionStringProviders\": {\n    \"Git\": \"System.Data.SQLite\"\n  }\n}\n");
        changes.Files["appsettings.Production.json"].ShouldBe(
            "{\n  \"ConnectionStringProviders\": {\n    \"Git\": \"System.Data.SqlClient\"\n  }\n}\n");
    }

    [Theory]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><PackageReference Include=\"MSTest.TestFramework\" Version=\"3.11.1\" /></ItemGroup></Project>", true)]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\" />", false)]
    public void Moves_a_test_projects_app_config_settings_and_no_other_projects(string projectText, bool moved)
    {
        var project = new ProjectSnapshot("App.Tests.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.Tests.csproj"] = projectText,
            ["app.config"] = Config("  <appSettings><add key=\"Berths:Limit\" value=\"12\" /></appSettings>"),
        });

        var changes = _codemod.Apply(project);

        if (moved)
        {
            changes.Files["appsettings.json"].ShouldBe("{\n  \"Berths:Limit\": \"12\"\n}\n");
            changes.Files["app.config"].ShouldNotBeNull().ShouldNotContain("appSettings");
        }
        else
        {
            changes.ShouldBeSameAs(ProjectChanges.None);
        }
    }

    [Fact]
    public void Cuts_a_transform_whose_overrides_change_nothing_without_writing_an_environment_file()
    {
        var changes = _codemod.Apply(Project(
            ("Web.config", Config("  <appSettings><add key=\"A\" value=\"1\" /></appSettings>")),
            ("Web.Release.config", Transform(
                "  <appSettings>\n    <add key=\"A\" value=\"1\" xdt:Transform=\"SetAttributes\" xdt:Locator=\"Match(key)\" />\n  </appSettings>"))));

        changes.Files.Keys.Order(StringComparer.Ordinal).ShouldBe(["Web.Release.config", "Web.config", "appsettings.json"]);
        changes.Files["Web.Release.config"].ShouldBe(
            "<?xml version=\"1.0\"?>\n<configuration xmlns:xdt=\"http://schemas.microsoft.com/XML-Document-Transform\">\n</configuration>");
        changes.Notes.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("<appSettings xdt:Transform=\"Replace\"><add key=\"A\" value=\"2\" /></appSettings>")]
    [InlineData("<appSettings><add key=\"B\" value=\"2\" xdt:Transform=\"Insert\" /></appSettings>")]
    [InlineData("<appSettings><add key=\"A\" xdt:Transform=\"Remove\" xdt:Locator=\"Match(key)\" /></appSettings>")]
    [InlineData("<appSettings><add key=\"A\" value=\"2\" xdt:Transform=\"SetAttributes\" xdt:Locator=\"Condition(@key='A')\" /></appSettings>")]
    [InlineData("<connectionStrings><add name=\"A\" connectionString=\"2\" xdt:Transform=\"SetAttributes\" xdt:Locator=\"Match(key)\" /></connectionStrings>")]
    public void Leaves_a_transform_it_cannot_convert_whole(string sections)
    {
        var transform = Transform("  " + sections);
        var changes = _codemod.Apply(Project(
            ("Web.config", Config("  <appSettings><add key=\"A\" value=\"1\" /></appSettings><connectionStrings><add name=\"A\" connectionString=\"1\" /></connectionStrings>")),
            ("Web.Release.config", transform)));

        changes.Files.Keys.Order(StringComparer.Ordinal).ShouldBe(["Web.config", "appsettings.json"]);
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Web.Release.config: its ");
    }

    [Fact]
    public void Leaves_sections_in_another_file_and_settings_under_a_location_alone_with_a_note()
    {
        var config = Config("""
              <appSettings file="secrets.config"><add key="A" value="1" /></appSettings>
              <connectionStrings><add name="Db" connectionString="Server=db.example" /></connectionStrings>
              <location path="admin"><appSettings><add key="B" value="2" /></appSettings></location>
            """);

        var changes = _codemod.Apply(Project(("Web.config", config)));

        changes.Files["appsettings.json"].ShouldBe("{\n  \"ConnectionStrings\": {\n    \"Db\": \"Server=db.example\"\n  }\n}\n");
        changes.Files["Web.config"]!.ShouldContain("<appSettings file=\"secrets.config\">");
        changes.Files["Web.config"]!.ShouldContain("<location path=\"admin\">");
        changes.Files["Web.config"]!.ShouldNotContain("connectionStrings");
        changes.Notes.Count.ShouldBe(2);
        changes.Notes[0].ShouldContain("appSettings is read from another file (file)");
        changes.Notes[1].ShouldContain("<location>");

        _codemod.CanApply(new ProjectSnapshot("App.csproj", Applied(project(config), changes))).ShouldBeFalse();

        static IReadOnlyDictionary<string, string> project(string text) =>
            new Dictionary<string, string> { ["App.csproj"] = "", ["Web.config"] = text };
    }

    [Fact]
    public void Leaves_a_project_with_appsettings_already_alone_with_a_note()
    {
        var changes = _codemod.Apply(Project(
            ("Web.config", Config("  <appSettings><add key=\"A\" value=\"1\" /></appSettings>")),
            ("AppSettings.json", "{}")));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("AppSettings.json already exists");
    }

    [Theory]
    // Not the root Web.config.
    [InlineData("Views/Web.config")]
    [InlineData("Areas/Admin/web.config")]
    [InlineData("App.config")]
    [InlineData("Web.Release.config")]
    public void Leaves_other_configs_alone(string path)
    {
        var project = Project((path, Config("  <appSettings><add key=\"A\" value=\"1\" /></appSettings>")));
        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Theory]
    // Nothing to move, or not XML.
    [InlineData("<configuration><system.web /></configuration>")]
    [InlineData("<configuration><connectionStrings configSource=\"connections.config\" /></configuration>")]
    [InlineData("<configuration><appSettings>")]
    public void Leaves_a_config_without_movable_settings_alone(string config)
    {
        var project = Project(("Web.config", config));
        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }
}
