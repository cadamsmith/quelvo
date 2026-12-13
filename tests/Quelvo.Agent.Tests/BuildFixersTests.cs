using Quelvo.Core;

namespace Quelvo.Agent.Tests;

/// <summary>
/// The deterministic build fixers (ADR 0146): before → after, idempotency, and the inputs they must leave alone. The error
/// messages are NuGet's own wording, as .NET SDK 10.0.405 printed them with <c>TreatWarningsAsErrors</c> on.
/// </summary>
public class BuildFixersTests
{
    private const string App = "src/App/App.csproj";
    private const string Lib = "src/Lib/Lib.csproj";

    private static BuildError Downgrade(string project, string id, string high, string low) => new("NU1605", project, project, null,
        $"Warning As Error: Detected package downgrade: {id} from {high} to {low}. Reference the package directly from the project to select a different version.");

    private static BuildError Unneeded(string project, string id) => new("NU1510", project, project, null,
        $"Warning As Error: PackageReference {id} will not be pruned. This package is automatically available and does not need to be referenced explicitly. Remove the PackageReference item.");

    private static BuildError Forwarded(string project, string ns, string type, string assembly) => new("CS1069", project, "src/App/Data/Db.cs", 16,
        $"The type name '{type}' could not be found in the namespace '{ns}'. This type has been forwarded to assembly '{assembly}, Version=0.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a' Consider adding a reference to that assembly.");

    private static BuildError Missing(string project, string id, string low, string high) => new("NU1603", project, project, null,
        $"Warning As Error: App depends on {id} (>= {low}) but {id} {low} was not found. {id} {high} was resolved instead.");

    private static string Project(params string[] lines) =>
        "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n" + string.Concat(lines.Select(l => "    " + l + "\n")) + "  </ItemGroup>\n</Project>\n";

    private static IReadOnlyDictionary<string, string> Fix(IBuildFixer fixer, IReadOnlyDictionary<string, string> projects, params BuildError[] errors)
    {
        var output = fixer.Fix(projects, errors);
        var result = new Dictionary<string, string>(projects, StringComparer.Ordinal);
        foreach (var (path, text) in output.Changed)
        {
            result[path] = text;
        }

        return result;
    }

    [Fact]
    public void A_downgraded_pin_is_raised_in_every_project_that_pins_it_at_the_low_version()
    {
        var projects = new Dictionary<string, string>
        {
            [App] = Project("<PackageReference Include=\"EntityFramework\" Version=\"6.4.0-preview3\" />", "<PackageReference Include=\"Owin\" Version=\"1.0.0\" />"),
            [Lib] = Project("<PackageReference Version=\"6.4.0-preview3\" Include=\"entityframework\" PrivateAssets=\"all\" />"),
        };

        var output = new PackageDowngradeFixer().Fix(projects, [Downgrade(App, "EntityFramework", "6.5.2", "6.4.0-preview3")]);

        output.Changed[App].ShouldBe(Project("<PackageReference Include=\"EntityFramework\" Version=\"6.5.2\" />", "<PackageReference Include=\"Owin\" Version=\"1.0.0\" />"));
        output.Changed[Lib].ShouldBe(Project("<PackageReference Version=\"6.5.2\" Include=\"entityframework\" PrivateAssets=\"all\" />"));
        output.Fixes.ShouldBe([
            new BuildFix("package-downgrade", App, "EntityFramework 6.4.0-preview3 -> 6.5.2"),
            new BuildFix("package-downgrade", Lib, "entityframework 6.4.0-preview3 -> 6.5.2"),
        ]);
    }

    [Fact]
    public void Raising_a_pin_is_idempotent_and_keeps_line_endings()
    {
        var projects = new Dictionary<string, string> { [App] = Project("<PackageReference Include=\"NuGet.Configuration\" Version=\"5.8.0-preview.3.6823\" />").Replace("\n", "\r\n", StringComparison.Ordinal) };
        var error = Downgrade(App, "NuGet.Configuration", "5.8.0", "5.8.0-preview.3.6823");

        var once = Fix(new PackageDowngradeFixer(), projects, error);
        var twice = Fix(new PackageDowngradeFixer(), once, error);

        once[App].ShouldBe(Project("<PackageReference Include=\"NuGet.Configuration\" Version=\"5.8.0\" />").Replace("\n", "\r\n", StringComparison.Ordinal));
        twice.ShouldBe(once);
    }

    [Fact]
    public void A_pin_written_another_way_or_at_another_version_is_left_alone()
    {
        var projects = new Dictionary<string, string>
        {
            [App] = Project(
                "<PackageReference Include=\"EntityFramework\" Version=\"[6.4.0-preview3]\" />",
                "<PackageReference Update=\"EntityFramework\" Version=\"6.4.0-preview3\" />",
                "<PackageReference Include=\"EntityFramework.Extended\" Version=\"6.4.0-preview3\" />",
                "<PackageReference Include=\"EntityFramework\">",
                "  <Version>6.4.0-preview3</Version>",
                "</PackageReference>"),
            [Lib] = Project("<PackageReference Include=\"EntityFramework\" Version=\"6.4.0\" />"),
        };

        new PackageDowngradeFixer().Fix(projects, [Downgrade(App, "EntityFramework", "6.5.2", "6.4.0-preview3")]).Changed.ShouldBeEmpty();
    }

    [Fact]
    public void A_downgrade_reported_with_two_higher_versions_is_left_for_a_person()
    {
        var projects = new Dictionary<string, string> { [App] = Project("<PackageReference Include=\"EntityFramework\" Version=\"6.4.0\" />") };

        new PackageDowngradeFixer().Fix(projects, [Downgrade(App, "EntityFramework", "6.5.0", "6.4.0"), Downgrade(Lib, "EntityFramework", "6.5.2", "6.4.0")])
            .Changed.ShouldBeEmpty();
    }

    [Fact]
    public void The_downgrade_fixer_ignores_other_errors_and_the_dependency_chain_lines()
    {
        var projects = new Dictionary<string, string> { [App] = Project("<PackageReference Include=\"EntityFramework\" Version=\"6.4.0\" />") };
        BuildError[] errors =
        [
            new("NU1605", App, App, null, " App -> Microsoft.EntityFramework.SqlServer 6.5.2 -> EntityFramework (>= 6.5.2) "),
            new("NU1605", App, App, null, " App -> EntityFramework (>= 6.4.0)"),
            new("NU1107", App, App, null, "Version conflict detected for EntityFramework. Install/reference EntityFramework 6.4.0 directly to project App to resolve this issue."),
            Unneeded(App, "EntityFramework"),
        ];

        new PackageDowngradeFixer().Fix(projects, errors).Changed.ShouldBeEmpty();
    }

    [Fact]
    public void A_package_the_framework_provides_is_removed_from_the_project_the_error_names()
    {
        var projects = new Dictionary<string, string>
        {
            [App] = Project(
                "<PackageReference Include=\"Microsoft.Extensions.Logging\" Version=\"2.2.0\" />",
                "<PackageReference Include=\"Owin\" Version=\"1.0.0\" />",
                "<PackageReference Include=\"System.Linq.Expressions\">",
                "  <Version>4.3.0</Version>",
                "</PackageReference>"),
            [Lib] = Project("<PackageReference Include=\"Microsoft.Extensions.Logging\" Version=\"2.2.0\" />"),
        };

        var output = new FrameworkProvidedPackageFixer().Fix(projects,
            [Unneeded(App, "Microsoft.Extensions.Logging"), Unneeded(App, "system.linq.expressions")]);

        output.Changed.Keys.ShouldBe([App]);
        output.Changed[App].ShouldBe(Project("<PackageReference Include=\"Owin\" Version=\"1.0.0\" />"));
        output.Fixes.ShouldBe([
            new BuildFix("framework-provided-package", App, "removed Microsoft.Extensions.Logging"),
            new BuildFix("framework-provided-package", App, "removed system.linq.expressions"),
        ]);
    }

    [Fact]
    public void Removing_a_framework_provided_package_is_idempotent()
    {
        var projects = new Dictionary<string, string> { [App] = Project("<PackageReference Include=\"System.Diagnostics.Debug\" Version=\"4.3.0\" />", "<PackageReference Include=\"Owin\" Version=\"1.0.0\" />") };
        var error = Unneeded(App, "System.Diagnostics.Debug");

        var once = Fix(new FrameworkProvidedPackageFixer(), projects, error);
        var twice = Fix(new FrameworkProvidedPackageFixer(), once, error);

        once[App].ShouldBe(Project("<PackageReference Include=\"Owin\" Version=\"1.0.0\" />"));
        twice.ShouldBe(once);
    }

    [Fact]
    public void The_framework_package_fixer_leaves_updates_look_alikes_and_unknown_projects_alone()
    {
        var projects = new Dictionary<string, string>
        {
            [App] = Project(
                "<PackageReference Update=\"Microsoft.Extensions.Http\" Version=\"2.2.0\" />",
                "<PackageReference Include=\"Microsoft.Extensions.Http.Polly\" Version=\"2.2.0\" />"),
        };

        new FrameworkProvidedPackageFixer().Fix(projects,
            [Unneeded(App, "Microsoft.Extensions.Http"), Unneeded("src/Gone/Gone.csproj", "Microsoft.Extensions.Http.Polly")]).Changed.ShouldBeEmpty();
    }

    [Fact]
    public void A_forwarded_type_gets_its_package_in_the_project_the_error_names()
    {
        var projects = new Dictionary<string, string>
        {
            [App] = Project("<PackageReference Include=\"Dapper\" Version=\"2.1.35\" />"),
            [Lib] = Project("<PackageReference Include=\"Owin\" Version=\"1.0.0\" />"),
        };

        var output = new ForwardedTypePackageFixer().Fix(projects,
        [
            Forwarded(App, "System.Data.SqlClient", "SqlConnection", "System.Data.SqlClient"),
            Forwarded(App, "System.Data.SqlClient", "SqlParameter", "System.Data.SqlClient"),
            Forwarded(App, "System.ServiceModel.Syndication", "SyndicationFeed", "System.ServiceModel.Syndication"),
        ]);

        output.Changed.Keys.ShouldBe([App]);
        output.Changed[App].ShouldBe(Project(
            "<PackageReference Include=\"Dapper\" Version=\"2.1.35\" />",
            "<PackageReference Include=\"System.Data.SqlClient\" Version=\"4.9.1\" />",
            "<PackageReference Include=\"System.ServiceModel.Syndication\" Version=\"10.0.16\" />"));
        output.Fixes.ShouldBe([
            new BuildFix("forwarded-type-package", App, "added System.Data.SqlClient 4.9.1"),
            new BuildFix("forwarded-type-package", App, "added System.ServiceModel.Syndication 10.0.16"),
        ]);
    }

    [Fact]
    public void A_Windows_only_package_says_so_in_its_fix()
    {
        var projects = new Dictionary<string, string> { [App] = Project() };

        var output = new ForwardedTypePackageFixer().Fix(projects,
        [
            Forwarded(App, "System.Drawing", "Bitmap", "System.Drawing.Common"),
            Forwarded(App, "System", "CodeExpression", "System.CodeDom"),
        ]);

        output.Fixes.ShouldBe([
            new BuildFix("forwarded-type-package", App, "added System.Drawing.Common 10.0.16 (Windows only: it throws PlatformNotSupportedException on Linux and macOS)"),
            new BuildFix("forwarded-type-package", App, "added System.CodeDom 10.0.16"),
        ]);
    }

    [Fact]
    public void Adding_a_forwarded_type_package_is_idempotent_and_keeps_line_endings()
    {
        var projects = new Dictionary<string, string> { [App] = "<Project Sdk=\"Microsoft.NET.Sdk\">\r\n</Project>\r\n" };
        var error = Forwarded(App, "System.Configuration", "ApplicationSettingsBase", "System.Configuration.ConfigurationManager");

        var once = Fix(new ForwardedTypePackageFixer(), projects, error);
        var twice = Fix(new ForwardedTypePackageFixer(), once, error);

        once[App].ShouldBe("<Project Sdk=\"Microsoft.NET.Sdk\">\r\n  <ItemGroup>\r\n    <PackageReference Include=\"System.Configuration.ConfigurationManager\" Version=\"10.0.16\" />\r\n  </ItemGroup>\r\n</Project>\r\n");
        twice.ShouldBe(once);
    }

    [Fact]
    public void The_forwarded_type_fixer_leaves_unknown_assemblies_existing_references_and_unknown_projects_alone()
    {
        var projects = new Dictionary<string, string>
        {
            [App] = Project("<PackageReference Include=\"system.data.sqlclient\" Version=\"4.8.6\" />"),
        };

        new ForwardedTypePackageFixer().Fix(projects,
        [
            Forwarded(App, "System.Data.SqlClient", "SqlConnection", "System.Data.SqlClient"),
            Forwarded(App, "System.Web", "HttpContext", "System.Web"),
            Forwarded("src/Gone/Gone.csproj", "System.ServiceModel.Syndication", "SyndicationFeed", "System.ServiceModel.Syndication"),
            new BuildError("CS0246", App, "src/App/Data/Db.cs", 3, "The type or namespace name 'SqlConnection' could not be found."),
        ]).Changed.ShouldBeEmpty();
    }

    [Fact]
    public void The_default_fixers_run_downgrades_first()
    {
        BuildFixers.Default.Select(f => f.Name).ShouldBe(["package-downgrade", "missing-version", "framework-provided-package", "forwarded-type-package"]);
    }

    [Fact]
    public void A_missing_version_is_raised_to_the_one_restore_resolved()
    {
        var projects = new Dictionary<string, string>
        {
            [App] = Project("<PackageReference Include=\"NuGet.Services.Owin\" Version=\"2.74.0\" />", "<PackageReference Include=\"Owin\" Version=\"1.0.0\" />"),
            [Lib] = Project("<PackageReference Include=\"NuGet.Services.Owin\" Version=\"2.80.0\" />"),
        };

        var output = new MissingVersionFixer().Fix(projects, [Missing(App, "NuGet.Services.Owin", "2.74.0", "2.81.0")]);

        output.Changed.Keys.ShouldBe([App]);
        output.Changed[App].ShouldBe(Project("<PackageReference Include=\"NuGet.Services.Owin\" Version=\"2.81.0\" />", "<PackageReference Include=\"Owin\" Version=\"1.0.0\" />"));
        output.Fixes.ShouldBe([new BuildFix("missing-version", App, "NuGet.Services.Owin 2.74.0 -> 2.81.0")]);
    }

    [Fact]
    public void Raising_a_missing_version_is_idempotent_and_ignores_other_errors()
    {
        var projects = new Dictionary<string, string> { [App] = Project("<PackageReference Include=\"NuGet.Services.Owin\" Version=\"2.74.0\" />") };
        var error = Missing(App, "NuGet.Services.Owin", "2.74.0", "2.81.0");

        var once = Fix(new MissingVersionFixer(), projects, error);
        var twice = Fix(new MissingVersionFixer(), once, error);

        twice.ShouldBe(once);
        new MissingVersionFixer().Fix(projects, [Downgrade(App, "NuGet.Services.Owin", "2.81.0", "2.74.0")]).Changed.ShouldBeEmpty();
    }
}
