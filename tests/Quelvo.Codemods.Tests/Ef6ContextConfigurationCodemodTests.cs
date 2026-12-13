namespace Quelvo.Codemods.Tests;

public class Ef6ContextConfigurationCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Ef6ContextConfiguration");

    private readonly Ef6ContextConfigurationCodemod _codemod = new();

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
            result[path] = text!;
        }

        return result;
    }

    private const string CodePath = "Data/Code.cs";

    private static ProjectSnapshot Project(params (string Path, string Text)[] files) =>
        new("App.csproj", new Dictionary<string, string>(files.Select(f => KeyValuePair.Create(f.Path, f.Text)), StringComparer.Ordinal)
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
        });

    private static ProjectSnapshot Code(string code) => Project((CodePath, code));

    /// <summary>The one source file's text after the codemod.</summary>
    private string Rewritten(string code)
    {
        var project = Code(code);
        return Applied(project.Files, _codemod.Apply(project))[CodePath];
    }

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", before));

        var after = Applied(before, changes);
        var expected = Folder("after");
        after.Keys.Order().ShouldBe(expected.Keys.Order());
        foreach (var (path, text) in expected)
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Data/SeedModel.Context.cs: SeedEntities is a database-first (EDMX) context.");
    }

    [Fact]
    public void Is_idempotent()
    {
        var before = Folder("before");
        var once = Applied(before, _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", before)));
        _codemod.Apply(new ProjectSnapshot("Garden.Web.csproj", once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Uses_an_IConfiguration_parameter_the_constructor_already_has()
    {
        // The shape configuration-injection leaves when the context also read ConfigurationManager.
        var file = """
            using System.Data.Entity;
            using Microsoft.Extensions.Configuration;

            namespace Garden.Web.Data;

            public class GardenContext : DbContext
            {
                private readonly IConfiguration _configuration;

                public GardenContext(IConfiguration configuration) : base("name=GardenContext")
                {
                    _configuration = configuration;
                }
            }
            """;

        Rewritten(file).ShouldBe("""
            using System.Data.Entity;
            using Microsoft.Extensions.Configuration;
            using System.Data.Entity.SqlServer;

            namespace Garden.Web.Data;

            [DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]
            public class GardenContext : DbContext
            {
                private readonly IConfiguration _configuration;

                public GardenContext(IConfiguration configuration) : base(configuration.GetConnectionString("GardenContext"))
                {
                    _configuration = configuration;
                }
            }
            """);
    }

    [Fact]
    public void Runs_after_configuration_injection_without_clashing()
    {
        var file = """
            using System.Configuration;
            using System.Data.Entity;

            namespace Garden.Web.Data;

            public class GardenContext : DbContext
            {
                public GardenContext() : base("name=GardenContext")
                {
                }

                public int Timeout() => int.Parse(ConfigurationManager.AppSettings["Garden:Timeout"]);
            }
            """;

        var injected = new ConfigurationInjectionCodemod().Apply(new CodemodFile(CodePath, file)).Content;

        Rewritten(injected).ShouldBe("""
            using Microsoft.Extensions.Configuration;
            using System.Data.Entity;
            using System.Data.Entity.SqlServer;

            namespace Garden.Web.Data;

            [DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]
            public class GardenContext : DbContext
            {
                private readonly IConfiguration _configuration;

                public GardenContext(IConfiguration configuration) : base(configuration.GetConnectionString("GardenContext"))
                {
                    _configuration = configuration;
                }

                public int Timeout() => int.Parse(_configuration["Garden:Timeout"]);
            }
            """);
    }

    [Fact]
    public void Adds_only_the_attribute_when_the_connection_string_is_passed_in()
    {
        var file = """
            using System.Data.Entity;

            namespace Garden.Web.Data;

            public class GardenContext : DbContext
            {
                public GardenContext(string connectionString) : base(connectionString)
                {
                }
            }
            """;

        Rewritten(file).ShouldBe("""
            using System.Data.Entity;
            using System.Data.Entity.SqlServer;

            namespace Garden.Web.Data;

            [DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]
            public class GardenContext : DbContext
            {
                public GardenContext(string connectionString) : base(connectionString)
                {
                }
            }
            """);
    }

    [Fact]
    public void Leaves_the_attribute_out_when_the_file_has_its_own_configuration()
    {
        var file = """
            using System.Data.Entity;

            namespace Garden.Web.Data;

            public class GardenConfiguration : DbConfiguration
            {
            }

            public class GardenContext : DbContext
            {
                public GardenContext() : base("name=GardenContext")
                {
                }
            }
            """;

        Rewritten(file).ShouldBe("""
            using System.Data.Entity;
            using Microsoft.Extensions.Configuration;

            namespace Garden.Web.Data;

            public class GardenConfiguration : DbConfiguration
            {
            }

            public class GardenContext : DbContext
            {
                public GardenContext(IConfiguration configuration) : base(configuration.GetConnectionString("GardenContext"))
                {
                }
            }
            """);
    }

    [Fact]
    public void Keeps_crlf_line_endings()
    {
        var file = ("using System.Data.Entity;\r\n\r\nnamespace G;\r\n\r\npublic class C : DbContext\r\n{\r\n    public C() : base(\"name=C\") { }\r\n}\r\n");

        Rewritten(file).ShouldBe(
            "using System.Data.Entity;\r\nusing Microsoft.Extensions.Configuration;\r\nusing System.Data.Entity.SqlServer;\r\n\r\nnamespace G;\r\n\r\n"
            + "[DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]\r\npublic class C : DbContext\r\n{\r\n"
            + "    public C(IConfiguration configuration) : base(configuration.GetConnectionString(\"C\")) { }\r\n}\r\n");
    }

    [Theory]
    // EDMX (database-first) contexts: generated, partial, or throwing UnintentionalCodeFirstException.
    [InlineData("// <auto-generated>\n// </auto-generated>\nusing System.Data.Entity;\npublic class C : DbContext { public C() : base(\"name=C\") { } }")]
    [InlineData("using System.Data.Entity;\npublic partial class C : DbContext { public C() : base(\"name=C\") { } }")]
    [InlineData("using System.Data.Entity;\npublic class C : DbContext { public C() : base(\"name=C\") { } protected override void OnModelCreating(DbModelBuilder b) { throw new UnintentionalCodeFirstException(); } }")]
    // Not a code-first DbContext of its own.
    [InlineData("using System.Data.Entity;\npublic abstract class C : DbContext { protected C() : base(\"name=C\") { } }")]
    [InlineData("public class C : IdentityDbContext<User> { public C() : base(\"name=C\") { } }")]
    [InlineData("public class C : Repository { public C() : base(\"name=C\") { } }")]
    // Already configured.
    [InlineData("using System.Data.Entity;\n[DbConfigurationType(typeof(GardenConfiguration))]\npublic class C : DbContext { public C(string s) : base(s) { } }")]
    [InlineData("using System.Data.Entity;\npublic class C : DbContext { static C() { DbConfiguration.SetConfiguration(new GardenConfiguration()); } public C(string s) : base(s) { } }")]
    // A constructor it cannot rewrite safely: the whole class is left.
    [InlineData("using System.Data.Entity;\npublic class C : DbContext { public C(string configuration) : base(\"name=C\") { } }")]
    [InlineData("using System.Data.Entity;\npublic class C : DbContext { public C() : base(\"name=C\") { } public C(IConfiguration c) : base(c.GetConnectionString(\"C\")) { } }")]
    public void Leaves_other_code_alone(string code)
    {
        _codemod.Apply(Code(code)).Files.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("base(\"GardenDb\")")]
    [InlineData("base(\"Data Source=.;Initial Catalog=Garden\")")]
    [InlineData("base(\"name=Garden;extra=1\")")]
    [InlineData("this(\"name=Garden\")")]
    public void Leaves_other_constructor_calls_alone(string initializer)
    {
        var file = $$"""
            using System.Data.Entity;
            using System.Data.Entity.SqlServer;

            [DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]
            public class C : DbContext
            {
                public C() : {{initializer}} { }
                public C(string s) : base(s) { }
            }
            """;

        _codemod.Apply(Code(file)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_an_EF_Core_context_alone()
    {
        var project = Code("""
            using Microsoft.EntityFrameworkCore;

            public class C : DbContext
            {
                public C(DbContextOptions options) : base(options) { }
            }
            """);

        var changes = _codemod.Apply(project);
        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_base_context_alone_with_a_note()
    {
        // The shape of a context that adds behaviour for the contexts that derive from it.
        var project = Project(
            ("Data/InterceptingContext.cs", """
                using System.Data.Entity;

                public class InterceptingContext : DbContext
                {
                    public InterceptingContext() : base("name=Garden") { }
                }
                """),
            ("Data/GardenContext.cs", """
                using System.Data.Entity;

                public class GardenContext : InterceptingContext
                {
                }
                """));

        var changes = _codemod.Apply(project);
        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Data/InterceptingContext.cs: InterceptingContext is a base class");
    }

    [Fact]
    public void Rewrites_only_the_constructor_when_a_config_file_names_a_configuration()
    {
        const string context = """
            using System.Data.Entity;

            public class C : DbContext
            {
                public C() : base("name=C") { }
            }
            """;
        var project = Project(
            (CodePath, context),
            ("Web.config", """<configuration><entityFramework codeConfigurationType="Garden.GardenConfiguration, Garden" /></configuration>"""));

        var changes = _codemod.Apply(project);
        changes.Files[CodePath].ShouldBe("""
            using System.Data.Entity;
            using Microsoft.Extensions.Configuration;

            public class C : DbContext
            {
                public C(IConfiguration configuration) : base(configuration.GetConnectionString("C")) { }
            }
            """);
        changes.Notes.ShouldHaveSingleItem().ShouldStartWith("Data/Code.cs: the project configures EF6 in Web.config");
    }

    [Fact]
    public void Leaves_other_file_types_alone()
    {
        var project = Project(("Views/Home/Index.cshtml", "@using System.Data.Entity\n@* class C : DbContext { C() : base(\"name=X\") { } } *@"));
        _codemod.CanApply(project).ShouldBeFalse();
        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }
}
