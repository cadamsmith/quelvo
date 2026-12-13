namespace Quelvo.Codemods.Tests;

public class ConfigurationInjectionCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "ConfigurationInjection");

    private readonly ConfigurationInjectionCodemod _codemod = new();

    private static CodemodFile Fixture(string name) =>
        new("Controllers/PlantsController.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private static CodemodFile Code(string code) => new("Services/Code.cs", code);

    [Fact]
    public void Rewrites_before_fixture_into_after_fixture()
    {
        _codemod.Apply(Fixture("before.cs")).Content.ShouldBe(Fixture("after.cs").Content);
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = _codemod.Apply(Fixture("before.cs"));
        _codemod.Apply(once).ShouldBeSameAs(once);
    }

    [Fact]
    public void Replaces_the_old_using_when_nothing_else_needs_it()
    {
        var file = Code("""
            using System.Configuration;

            namespace Garden.Web;

            public class Sprinkler
            {
                private readonly int _zones;

                public Sprinkler(int zones)
                {
                    _zones = zones;
                }

                public bool Enabled => bool.Parse(ConfigurationManager.AppSettings["Garden:Sprinkler"]);
            }
            """);

        _codemod.Apply(file).Content.ShouldBe("""
            using Microsoft.Extensions.Configuration;

            namespace Garden.Web;

            public class Sprinkler
            {
                private readonly int _zones;
                private readonly IConfiguration _configuration;

                public Sprinkler(int zones, IConfiguration configuration)
                {
                    _configuration = configuration;
                    _zones = zones;
                }

                public bool Enabled => bool.Parse(_configuration["Garden:Sprinkler"]);
            }
            """);
    }

    [Fact]
    public void Leaves_an_attribute_class_whose_uses_could_not_pass_the_configuration()
    {
        var file = new CodemodFile("Filters/ListGate.cs",
            "using System.Configuration;\npublic class ListGateAttribute : ActionFilterAttribute\n{\n    public string Key => ConfigurationManager.AppSettings[\"ListKey\"];\n}\n");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Reuses_an_IConfiguration_field_the_class_already_has()
    {
        var file = Code("""
            using System.Configuration;
            using Microsoft.Extensions.Configuration;

            namespace Garden.Web;

            public class Sprinkler
            {
                private readonly IConfiguration _settings;

                public Sprinkler(IConfiguration settings)
                {
                    _settings = settings;
                }

                public string Zone() => ConfigurationManager.AppSettings["Garden:Zone"];
            }
            """);

        _codemod.Apply(file).Content.ShouldBe("""
            using System.Configuration;
            using Microsoft.Extensions.Configuration;

            namespace Garden.Web;

            public class Sprinkler
            {
                private readonly IConfiguration _settings;

                public Sprinkler(IConfiguration settings)
                {
                    _settings = settings;
                }

                public string Zone() => _settings["Garden:Zone"];
            }
            """);
    }

    [Fact]
    public void Adds_the_parameter_on_its_own_line_when_the_others_are()
    {
        var file = Code("""
            using System.Configuration;

            namespace Garden.Web;

            public class Sprinkler
            {
                private readonly int _zones;

                public Sprinkler(
                    int zones)
                {
                }

                public string Zone() => ConfigurationManager.AppSettings["Garden:Zone"];
            }
            """);

        _codemod.Apply(file).Content.ShouldContain("""
                public Sprinkler(
                    int zones,
                    IConfiguration configuration)
                {
                    _configuration = configuration;
                }
            """);
    }

    [Fact]
    public void Opens_a_one_line_empty_constructor_body()
    {
        var file = Code("""
            using System.Configuration;

            namespace Garden.Web;

            public class Sprinkler
            {
                public Sprinkler() { }

                public string Zone() => ConfigurationManager.AppSettings["Garden:Zone"];
            }
            """);

        _codemod.Apply(file).Content.ShouldContain("""
                private readonly IConfiguration _configuration;

                public Sprinkler(IConfiguration configuration) {
                    _configuration = configuration;
                }
            """);
    }

    [Fact]
    public void Adds_the_using_after_the_last_one_when_the_code_is_fully_qualified()
    {
        var file = Code("""
            using System;

            namespace Garden.Web;

            public class Sprinkler
            {
                public string Zone() => System.Configuration.ConfigurationManager.AppSettings["Garden:Zone"];
            }
            """);

        var result = _codemod.Apply(file).Content;

        result.ShouldStartWith("""
            using System;
            using Microsoft.Extensions.Configuration;

            """);
        result.ShouldContain("public string Zone() => _configuration[\"Garden:Zone\"];");
    }

    [Fact]
    public void Keeps_crlf_line_endings()
    {
        var file = Code(
            "using System.Configuration;\r\n\r\nnamespace Garden.Web\r\n{\r\n    public class Sprinkler\r\n    {\r\n" +
            "        public string Zone()\r\n        {\r\n            return ConfigurationManager.AppSettings[\"Garden:Zone\"];\r\n        }\r\n    }\r\n}\r\n");

        _codemod.Apply(file).Content.ShouldBe(
            "using Microsoft.Extensions.Configuration;\r\n\r\nnamespace Garden.Web\r\n{\r\n    public class Sprinkler\r\n    {\r\n" +
            "        private readonly IConfiguration _configuration;\r\n\r\n" +
            "        public Sprinkler(IConfiguration configuration)\r\n        {\r\n            _configuration = configuration;\r\n        }\r\n\r\n" +
            "        public string Zone()\r\n        {\r\n            return _configuration[\"Garden:Zone\"];\r\n        }\r\n    }\r\n}\r\n");
    }

    [Theory]
    // Where no instance field is in reach.
    [InlineData("public static class C { public static string Z => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C { public static string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C { private readonly string _z = ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C { public string Z { get; } = ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C : B { public C() : base(ConfigurationManager.AppSettings[\"Z\"]) { } }")]
    [InlineData("public class C { public Func<string> Z() => static () => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public struct C { public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public record C { public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    // Classes a constructor parameter would not reach cleanly.
    [InlineData("public partial class C { public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public abstract class C { public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C(int a) { public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C { public C() { } public C(int a) { } public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C { private C() { } public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C { public C() => Z(); public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class C { public string Z(string configuration) => ConfigurationManager.AppSettings[configuration]; }")]
    [InlineData("public class C { private int _configuration; public string Z() => ConfigurationManager.AppSettings[\"Z\"]; }")]
    [InlineData("public class MvcApplication : System.Web.HttpApplication { void Application_Start() { var z = ConfigurationManager.AppSettings[\"Z\"]; } }")]
    [InlineData("public class Default : Page { void Page_Load() { var z = ConfigurationManager.AppSettings[\"Z\"]; } }")]
    // Test classes: the test framework builds them and has no IConfiguration to pass.
    [InlineData("public class C { [Fact] public void Z() { var z = ConfigurationManager.AppSettings[\"Z\"]; } }")]
    [InlineData("public class C { [Xunit.TheoryAttribute] public void Z(int a) { var z = ConfigurationManager.AppSettings[\"Z\"]; } }")]
    [InlineData("[TestClass] public class C { public void Z() { var z = ConfigurationManager.AppSettings[\"Z\"]; } }")]
    [InlineData("[TestFixture] public class C { public void Z() { var z = ConfigurationManager.AppSettings[\"Z\"]; } }")]
    // Reads it does not translate.
    [InlineData("public class C { public string Z() => ConfigurationManager.AppSettings[0]; }")]
    [InlineData("public class C { public string[] Z() => ConfigurationManager.AppSettings.AllKeys; }")]
    [InlineData("public class C { public string Z() => ConfigurationManager.ConnectionStrings[\"Z\"].ProviderName; }")]
    [InlineData("public class C { public string Z() => ConfigurationManager.ConnectionStrings[\"Z\"]?.ConnectionString; }")]
    [InlineData("public class C { public object Z() => ConfigurationManager.GetSection(\"z\"); }")]
    [InlineData("public class C { public string Z() => Settings.AppSettings[\"Z\"]; }")]
    public void Leaves_other_code_alone(string code)
    {
        var file = Code("using System.Configuration;\n\n" + code + "\n");
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_other_file_types_alone()
    {
        var view = new CodemodFile("Views/Plants/Index.cshtml", "@ConfigurationManager.AppSettings[\"Garden:Owner\"]");

        _codemod.CanApply(view).ShouldBeFalse();
        _codemod.Apply(view).ShouldBeSameAs(view);
    }

    [Fact]
    public void Leaves_a_class_the_project_creates_with_new_and_injects_the_others()
    {
        const string reporter = "using System.Configuration;\nnamespace App { public class Reporter { public string Root() => ConfigurationManager.AppSettings[\"Root\"]; } }\n";
        const string sender = "using System.Configuration;\nnamespace App { public class Sender { public string Host() => ConfigurationManager.AppSettings[\"Host\"]; } }\n";
        const string caller = "namespace App { class Caller { object R = new Reporter(); } }\n";
        var project = new ProjectSnapshot("App.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Reporter.cs"] = reporter,
            ["Sender.cs"] = sender,
            ["Caller.cs"] = caller,
        });

        var changes = ((IProjectCodemod)_codemod).Apply(project);

        changes.Files.Keys.ShouldBe(["Sender.cs"]);
        changes.Files["Sender.cs"].ShouldNotBeNull().ShouldContain("IConfiguration configuration");
    }
}
