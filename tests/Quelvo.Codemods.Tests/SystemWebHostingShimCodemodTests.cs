using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Quelvo.Codemods.Tests;

public class SystemWebHostingShimCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SystemWebHostingShim");
    private const string ProjectFile = "Quay.Jobs.csproj";
    private readonly SystemWebHostingShimCodemod _codemod = new();

    private static Dictionary<string, string> Folder(string name)
    {
        var root = Path.Combine(FixtureDir, name);
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Applied(Dictionary<string, string> files, ProjectChanges changes)
    {
        var result = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, text) in changes.Files)
        {
            result[path] = text!;
        }

        return result;
    }

    private static ProjectSnapshot Library(string source) =>
        new("Quay.Core.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Quay.Core.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />\n",
            ["A.cs"] = source,
        });

    [Fact]
    public void Rewrites_before_folder_into_after_folder()
    {
        var before = Folder("before");
        var changes = _codemod.Apply(new ProjectSnapshot(ProjectFile, before));
        var after = Applied(before, changes);

        after.Keys.Order(StringComparer.Ordinal).ShouldBe(Folder("after").Keys.Order(StringComparer.Ordinal));
        foreach (var (path, text) in Folder("after"))
        {
            after[path].ShouldBe(text, $"File: {path}");
        }

        changes.Notes.ShouldBeEmpty();
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = Applied(Folder("before"), _codemod.Apply(new ProjectSnapshot(ProjectFile, Folder("before"))));

        _codemod.Apply(new ProjectSnapshot(ProjectFile, once)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void A_library_gets_a_note_with_the_line_for_Program_cs()
    {
        var changes = _codemod.Apply(Library(
            "using System.Web.Hosting;\nnamespace Quay.Core { class Worker : IRegisteredObject { public void Stop(bool immediate) { } } }\n"));

        changes.Files.Keys.ShouldBe(["A.cs", "SystemWebHosting.cs"], ignoreOrder: true);
        changes.Files["A.cs"].ShouldStartWith("using Quay.Core.SystemWebHosting;\n");
        changes.Notes.ShouldHaveSingleItem().ShouldEndWith(
            "global::Quay.Core.SystemWebHosting.HostingEnvironment.Configure(app.Lifetime.ApplicationStopping, app.Lifetime.StopApplication);");
    }

    [Theory]
    // Only the members the shim doesn't have: hosting-environment-static-accessor's, or left with its note.
    [InlineData("using System.Web.Hosting;\nclass A { string B() => HostingEnvironment.MapPath(\"~/App_Data\"); }\n")]
    [InlineData("using System.Web.Hosting;\nclass A { bool B(string p) => HostingEnvironment.VirtualPathProvider.FileExists(p); }\n")]
    // ASP.NET Core's own hosting environment.
    [InlineData("using Microsoft.AspNetCore.Hosting;\nclass A { A(IWebHostEnvironment hostingEnvironment) { } }\n")]
    public void Leaves_code_that_uses_none_of_the_shim(string code)
    {
        _codemod.Apply(Library(code)).Files.ShouldBeEmpty();
    }

    [Fact]
    public void Leaves_a_project_that_already_has_the_namespace()
    {
        var project = Library("using System.Web.Hosting;\nclass A : IRegisteredObject { public void Stop(bool immediate) { } }\n");
        var files = new Dictionary<string, string>(project.Files, StringComparer.Ordinal)
        {
            ["Hosting.cs"] = "namespace Quay.Core.SystemWebHosting { interface IRegisteredObject { void Stop(bool immediate); } }\n",
        };

        _codemod.Apply(new ProjectSnapshot(project.ProjectFile, files)).ShouldBe(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_test_project()
    {
        var project = new ProjectSnapshot("Quay.Core.Tests.csproj", new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Quay.Core.Tests.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <ItemGroup>\n    <PackageReference Include=\"xunit.v3\" />\n  </ItemGroup>\n</Project>\n",
            ["A.cs"] = "using System.Web.Hosting;\nclass A { void B(object main) => ((IRegisteredObject)main).Stop(false); }\n",
        });

        _codemod.CanApply(project).ShouldBeFalse();
    }

    [Fact]
    public async Task The_shim_stops_objects_and_work_as_IIS_did()
    {
        var assembly = Compile(Folder("after")["SystemWebHosting.cs"],
            """
            using System;
            using System.Collections.Concurrent;
            using System.Threading;
            using System.Threading.Tasks;
            using Quay.Jobs.SystemWebHosting;

            public class Probe : IRegisteredObject
            {
                public static readonly ConcurrentQueue<string> Log = new();
                private readonly string _name;
                private readonly bool _unregisters;

                private Probe(string name, bool unregisters)
                {
                    _name = name;
                    _unregisters = unregisters;
                }

                public void Stop(bool immediate)
                {
                    Log.Enqueue($"{_name} stop {immediate}");
                    if (!immediate && _unregisters)
                    {
                        HostingEnvironment.UnregisterObject(this);
                    }
                }

                public static void Start()
                {
                    HostingEnvironment.ShutdownTimeout = TimeSpan.FromMilliseconds(300);
                    HostingEnvironment.RegisterObject(new Probe("quick", unregisters: true));
                    HostingEnvironment.RegisterObject(new Probe("slow", unregisters: false));
                    HostingEnvironment.QueueBackgroundWorkItem(async token =>
                    {
                        try
                        {
                            await Task.Delay(Timeout.Infinite, token);
                        }
                        catch (TaskCanceledException)
                        {
                            Log.Enqueue("work cancelled");
                        }
                    });
                }
            }
            """);
        var hosting = assembly.GetType("Quay.Jobs.SystemWebHosting.HostingEnvironment").ShouldNotBeNull();
        var probe = assembly.GetType("Probe").ShouldNotBeNull();
        var log = (System.Collections.Concurrent.ConcurrentQueue<string>)probe.GetField("Log")!.GetValue(null)!;
        using var stopping = new CancellationTokenSource();
        var stopped = false;

        hosting.GetMethod("Configure")!.Invoke(null, [stopping.Token, (Action)(() => stopped = true)]);
        probe.GetMethod("Start")!.Invoke(null, null);
        hosting.GetMethod("InitiateShutdown")!.Invoke(null, null);
        await stopping.CancelAsync();

        stopped.ShouldBeTrue();

        // The work's token is cancelled at once; the thread pool may run its handler after the 300 ms the shim waits.
        for (var waited = 0; !log.Contains("work cancelled") && waited < 10_000; waited += 50)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        // Stop(false) to every object; the one that stayed registered past the timeout gets Stop(true), after them.
        // The work ended when its token was cancelled, whenever the thread pool ran it: before the timeout or after.
        log.ShouldBe(["quick stop False", "slow stop False", "work cancelled", "slow stop True"], ignoreOrder: true);
        var order = log.ToList();
        order.IndexOf("slow stop True").ShouldBeGreaterThan(order.IndexOf("slow stop False"));
        order.IndexOf("slow stop True").ShouldBeGreaterThan(order.IndexOf("quick stop False"));
    }

    private static Assembly Compile(params string[] sources)
    {
        var compilation = CSharpCompilation.Create("Shim" + Guid.NewGuid().ToString("N"),
            sources.Select(s => CSharpSyntaxTree.ParseText(s, cancellationToken: TestContext.Current.CancellationToken)),
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(a => MetadataReference.CreateFromFile(a)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics));
        return Assembly.Load(stream.ToArray());
    }
}
