namespace Quelvo.Codemods.Tests;

public class ConfigurationHolderSetupCodemodTests
{
    private readonly ConfigurationHolderSetupCodemod _codemod = new();

    private static string Holder(string ns) => $$"""
        namespace {{ns}}
        {
            public static class CurrentConfiguration
            {
                public static void Configure(Microsoft.Extensions.Configuration.IConfiguration value) { }
            }
        }
        """;

    private static string Program(string afterBuild = "") =>
        GlobalAsaxProgramCodemod.Header + "\nvar builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n" + afterBuild + "app.Run();\n";

    private static ProjectSnapshot App(string program, Dictionary<string, string>? own = null, params ProjectSnapshot[] references)
    {
        var files = new Dictionary<string, string>(own ?? [], StringComparer.Ordinal)
        {
            ["Tides.Web.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk.Web\" />",
            ["Program.cs"] = program,
        };
        return new ProjectSnapshot("Tides.Web.csproj", files) { References = references };
    }

    private static ProjectSnapshot Library(string name, string ns) =>
        new($"{name}.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"{name}.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["CurrentConfiguration.cs"] = Holder(ns),
        });

    [Fact]
    public void Sets_up_a_referenced_projects_holder_after_Build()
    {
        var changes = _codemod.Apply(App(Program(), null, Library("Tides.Data", "Tides.Data")));

        changes.Files["Program.cs"].ShouldBe(GlobalAsaxProgramCodemod.Header
            + "\nvar builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n"
            + "// Referenced projects read configuration through their holders (ADR 0188).\n"
            + "global::Tides.Data.CurrentConfiguration.Configure(app.Configuration);\n"
            + "app.Run();\n");
    }

    [Fact]
    public void Puts_new_holders_after_the_ones_already_set_up()
    {
        var setUp = "// Static code reads configuration through it (ADR 0165).\nglobal::Tides.Web.CurrentConfiguration.Configure(app.Configuration);\n";
        var own = new Dictionary<string, string> { ["CurrentConfiguration.cs"] = Holder("Tides.Web") };

        var changes = _codemod.Apply(App(Program(setUp), own, Library("Tides.Data", "Tides.Data")));

        changes.Files["Program.cs"]!.ShouldContain(
            "global::Tides.Web.CurrentConfiguration.Configure(app.Configuration);\n"
            + "// Referenced projects read configuration through their holders (ADR 0188).\n"
            + "global::Tides.Data.CurrentConfiguration.Configure(app.Configuration);\napp.Run();");
    }

    [Fact]
    public void Is_idempotent()
    {
        var project = App(Program(), null, Library("Tides.Data", "Tides.Data"));
        var once = project with { Files = new Dictionary<string, string>(project.Files) { ["Program.cs"] = _codemod.Apply(project).Files["Program.cs"]! } };

        _codemod.Apply(once).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_holders_already_set_up_alone()
    {
        var setUp = "global::Tides.Data.CurrentConfiguration.Configure(app.Configuration);\n";
        _codemod.Apply(App(Program(setUp), null, Library("Tides.Data", "Tides.Data"))).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_Program_it_did_not_write_alone()
    {
        var project = App("var app = WebApplication.CreateBuilder(args).Build();\napp.Run();\n", null, Library("Tides.Data", "Tides.Data"));
        _codemod.CanApply(project).ShouldBeFalse();
    }

    [Fact]
    public void Leaves_an_app_without_holders_alone()
    {
        _codemod.CanApply(App(Program())).ShouldBeFalse();
    }
}
