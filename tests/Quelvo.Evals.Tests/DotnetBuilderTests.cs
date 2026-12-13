using Quelvo.Core;
using Quelvo.Evals;

namespace Quelvo.Evals.Tests;

public sealed class DotnetBuilderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("quelvo-builder-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static readonly string Exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    [Fact]
    public void Builds_with_the_dotnet_host_this_process_runs_on()
    {
        var host = Path.Combine(_root, "sdk-a", Exe);

        DotnetBuilder.DotnetHost(host, _ => null, "ARM64").ShouldBe(host);
    }

    [Fact]
    public void Started_through_a_launcher_builds_with_the_dotnet_in_dotnet_root_for_the_architecture_first()
    {
        var arch = Path.Combine(_root, "arch");
        var plain = Path.Combine(_root, "plain");
        foreach (var folder in new[] { arch, plain })
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, Exe), "");
        }

        var environment = new Dictionary<string, string> { ["DOTNET_ROOT_ARM64"] = arch, ["DOTNET_ROOT"] = plain };
        var launcher = Path.Combine(_root, "bin", "quelvo");

        DotnetBuilder.DotnetHost(launcher, n => environment.GetValueOrDefault(n), "ARM64").ShouldBe(Path.Combine(arch, Exe));
        DotnetBuilder.DotnetHost(launcher, n => environment.GetValueOrDefault(n), "X64").ShouldBe(Path.Combine(plain, Exe));
    }

    [Fact]
    public void Falls_back_to_dotnet_on_the_path()
    {
        // A DOTNET_ROOT without a dotnet in it does not count.
        DotnetBuilder.DotnetHost(Path.Combine(_root, "bin", "quelvo"), _ => Path.Combine(_root, "missing"), "ARM64").ShouldBe("dotnet");
        DotnetBuilder.DotnetHost(null, _ => null, "ARM64").ShouldBe("dotnet");
    }

    [Fact]
    public void Lists_the_packages_restored_only_as_a_dotnet_framework_build()
    {
        var root = Path.Combine(Path.GetTempPath(), "app");
        var line = $"{root}/Web/Web.csproj : warning NU1701: Package 'UcdArch 5.1.0.145' was restored using '.NETFramework,Version=v4.6.1, "
                   + $".NETFramework,Version=v4.8.1' instead of the project target framework 'net10.0'. This package may not be fully compatible with your project. [{root}/Web/Web.csproj]";

        var packages = BuildOutputParser.FrameworkPackages($"{line}\n{line}\r\nWeb.cs(1,1): error CS0246: x [{root}/Web/Web.csproj]\n", root);

        packages.ShouldBe(["UcdArch 5.1.0.145 (Web/Web.csproj)"]);
        BuildOutputParser.FrameworkPackages($"warning NU1701: Package 'Antlr 3.4.1' was restored using 'x' instead of 'net10.0'. [{root}/App.sln]", root)
            .ShouldBe(["Antlr 3.4.1"]);
        BuildOutputParser.Parse(line, root).ShouldBeEmpty();
    }

    [Fact]
    public void Parses_compiler_errors_relative_to_the_app_folder_and_drops_repeats()
    {
        var root = Path.Combine(Path.GetTempPath(), "app");
        var line = $"{root}/Lib/Serializing.cs(11,39): error SYSLIB0011: 'BinaryFormatter' is obsolete [{root}/Lib/Lib.csproj]";

        var errors = BuildOutputParser.Parse($"{line}\n  {line}\r\nsome other line\n", root);

        errors.ShouldBe([new BuildError("SYSLIB0011", "Lib/Lib.csproj", "Lib/Serializing.cs", 11, "'BinaryFormatter' is obsolete")]);
    }

    [Fact]
    public void Parses_errors_without_a_position_or_a_file()
    {
        var root = "/work/app";
        var output = """
            /work/app/Web/Web.csproj : error NU1101: Unable to find package Foo.Bar. No packages exist with this id in source(s): nuget.org
            MSBUILD : error MSB1009: Project file does not exist.
            """;

        var errors = BuildOutputParser.Parse(output, root);

        errors.ShouldBe(
        [
            new BuildError("NU1101", "Web/Web.csproj", "Web/Web.csproj", null,
                "Unable to find package Foo.Bar. No packages exist with this id in source(s): nuget.org"),
            new BuildError("MSB1009", null, null, null, "Project file does not exist."),
        ]);
    }

    [Fact]
    public void Strips_the_temp_folder_whether_or_not_it_has_the_private_prefix()
    {
        var errors = BuildOutputParser.Parse(
            "/private/var/folders/x/app/A.cs(1,1): error CS0001: bad /var/folders/x/app/B.cs [/var/folders/x/app/P.csproj]",
            "/var/folders/x/app");

        errors.ShouldBe([new BuildError("CS0001", "P.csproj", "A.cs", 1, "bad B.cs")]);
    }

    /// <summary>A solution with a Web Site project fails this way on the .NET SDK, with "Solution file" as the subcategory (ADR 0152).</summary>
    [Fact]
    public void Parses_errors_with_a_subcategory()
    {
        var errors = BuildOutputParser.Parse(
            "/work/app/GC.sln : Solution file error MSB4249: Unable to build website project \"GC\". [/work/app/GC.sln]",
            "/work/app");

        errors.ShouldBe([new BuildError("MSB4249", "GC.sln", "GC.sln", null, "Unable to build website project \"GC\".")]);
    }

    /// <summary>
    /// A missing project in a support folder beside the app folder, reported from the SDK's own targets (ADR 0152): nothing of
    /// the machine may remain, neither the work folder nor the SDK's location.
    /// </summary>
    [Fact]
    public void Relocates_paths_outside_the_app_folder()
    {
        var work = Path.Combine(Path.GetTempPath(), "quelvo-eval-x");
        var app = Path.Combine(work, "Gap", "Solution");
        var missing = Path.Combine(work, "Gap", "tools", "Cas", "Cas.csproj");
        var error = new BuildError("MSB3202", "Cg2Solution.sln", "/home/someone/.dotnet/sdk/10.0.405/NuGet.targets", 521,
            $"The project file \"{missing}\" was not found.");

        var relocated = BuildOutputParser.Relocate(error, app, work);

        relocated.ShouldBe(new BuildError("MSB3202", "Cg2Solution.sln", "NuGet.targets", 521,
            "The project file \"../../Gap/tools/Cas/Cas.csproj\" was not found."));
    }

    [Fact]
    public void Warnings_are_not_errors()
    {
        BuildOutputParser.Parse("/a/B.cs(1,1): warning CS0618: obsolete [/a/P.csproj]", "/a").ShouldBeEmpty();
    }

    [Fact]
    public async Task A_folder_without_a_solution_does_not_build()
    {
        var outcome = await new DotnetBuilder().BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);

        outcome.Succeeded.ShouldBeFalse();
        outcome.Targets.ShouldBeEmpty();
        outcome.Failure.ShouldBe("no .sln or .slnx file at the top of the app folder");
    }

    /// <summary>A real <c>dotnet build</c> of a one-project solution with one compile error. No packages, so no network.</summary>
    [Fact]
    public async Task Builds_each_solution_and_reports_its_errors()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Lib"));
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution>\n  <Project Path=\"Lib/Lib.csproj\" />\n</Solution>\n");
        File.WriteAllText(Path.Combine(_root, "Lib", "Lib.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_root, "Lib", "Broken.cs"), "namespace Lib;\n\npublic class Broken : MissingBase { }\n");

        var outcome = await new DotnetBuilder().BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);

        outcome.Succeeded.ShouldBeFalse();
        outcome.Targets.ShouldBe(["App.slnx"]);
        var error = outcome.Errors.ShouldHaveSingleItem();
        error.Code.ShouldBe("CS0246");
        error.Project.ShouldBe("Lib/Lib.csproj");
        error.File.ShouldBe("Lib/Broken.cs");
        error.Line.ShouldBe(3);
        error.Message.ShouldContain("MissingBase");

        File.WriteAllText(Path.Combine(_root, "Lib", "Broken.cs"), "namespace Lib;\n\npublic class Broken { }\n");
        var fixedOutcome = await new DotnetBuilder().BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);

        fixedOutcome.Succeeded.ShouldBeTrue();
        fixedOutcome.Errors.ShouldBeEmpty();
    }

    /// <summary>
    /// The eval's builder turns NuGet's audit off as a global property (ADR 0150), over a project that turns it on. A target
    /// reports the value it sees as an error, so this needs no package and no network.
    /// </summary>
    [Fact]
    public async Task Turning_the_audit_off_overrides_the_project_without_changing_it()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Lib"));
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution>\n  <Project Path=\"Lib/Lib.csproj\" />\n</Solution>\n");
        var project = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <NuGetAudit>true</NuGetAudit>
              </PropertyGroup>
              <Target Name="ReportAudit" BeforeTargets="Build">
                <Error Code="QA0001" Text="NuGetAudit is $(NuGetAudit)" />
              </Target>
            </Project>
            """;
        File.WriteAllText(Path.Combine(_root, "Lib", "Lib.csproj"), project);

        var kept = await new DotnetBuilder().BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);
        var off = await new DotnetBuilder(nuGetAudit: false).BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);

        kept.Errors.ShouldHaveSingleItem().Message.ShouldBe("NuGetAudit is true");
        off.Errors.ShouldHaveSingleItem().Message.ShouldBe("NuGetAudit is false");
        File.ReadAllText(Path.Combine(_root, "Lib", "Lib.csproj")).ShouldBe(project);
    }

    /// <summary>
    /// The eval keeps NU1701 a warning as a global property (ADR 0167), over a project that treats warnings as errors. A
    /// target reports the value it sees, so this needs no package and no network.
    /// </summary>
    [Fact]
    public async Task Keeping_framework_packages_as_warnings_overrides_the_project_without_changing_it()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Lib"));
        File.WriteAllText(Path.Combine(_root, "App.slnx"), "<Solution>\n  <Project Path=\"Lib/Lib.csproj\" />\n</Solution>\n");
        var project = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
              </PropertyGroup>
              <Target Name="ReportWarnings" BeforeTargets="Build">
                <Error Code="QA0002" Text="WarningsNotAsErrors is '$(WarningsNotAsErrors)'" />
              </Target>
            </Project>
            """;
        File.WriteAllText(Path.Combine(_root, "Lib", "Lib.csproj"), project);

        var kept = await new DotnetBuilder().BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);
        var eval = await new DotnetBuilder(nuGetAudit: false, frameworkPackagesAsErrors: false).BuildAsync(_root, cancellationToken: TestContext.Current.CancellationToken);

        kept.Errors.ShouldHaveSingleItem().Message.ShouldBe("WarningsNotAsErrors is ''");
        eval.Errors.ShouldHaveSingleItem().Message.ShouldBe("WarningsNotAsErrors is 'NU1701'");
        File.ReadAllText(Path.Combine(_root, "Lib", "Lib.csproj")).ShouldBe(project);
    }
}
