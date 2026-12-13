namespace Quelvo.Codemods.Tests;

public class LogicalCallDataCodemodTests
{
    private const string ProjectFile = "Harbour.Data/Harbour.Data.csproj";
    private readonly LogicalCallDataCodemod _codemod = new();

    private const string Strategy = """
        using System.Runtime.Remoting.Messaging;

        namespace Harbour.Data.Entities
        {
            public static class TideStrategy
            {
                public static bool Suspended
                {
                    get { return (bool?)CallContext.LogicalGetData("SuspendTideStrategy") ?? false; }
                    set { System.Runtime.Remoting.Messaging.CallContext.LogicalSetData("SuspendTideStrategy", value); }
                }
            }
        }

        """;

    private static ProjectSnapshot Project(string code) => new(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
        ["Harbour.Data/Entities/TideStrategy.cs"] = code,
    });

    [Fact]
    public void Reads_and_writes_logical_data_through_a_generated_AsyncLocal_holder()
    {
        var changes = _codemod.Apply(Project(Strategy));

        changes.Files["Harbour.Data/Entities/TideStrategy.cs"].ShouldBe(Strategy
            .Replace("(bool?)CallContext.LogicalGetData(", "(bool?)LogicalCallData.GetData(", StringComparison.Ordinal)
            .Replace("System.Runtime.Remoting.Messaging.CallContext.LogicalSetData(", "LogicalCallData.SetData(", StringComparison.Ordinal));
        var holder = changes.Files["Harbour.Data/LogicalCallData.cs"].ShouldNotBeNull();
        holder.ShouldContain("namespace Harbour.Data;");
        holder.ShouldContain("AsyncLocal<ImmutableDictionary<string, object?>>");
    }

    [Fact]
    public void Imports_the_root_namespace_where_the_file_is_outside_it()
    {
        var changes = _codemod.Apply(Project("namespace Elsewhere { static class A { static object B => CallContext.LogicalGetData(\"b\"); } }\n"));

        changes.Files["Harbour.Data/Entities/TideStrategy.cs"].ShouldNotBeNull().ShouldContain("using Harbour.Data;");
    }

    [Fact]
    public void Is_idempotent()
    {
        var once = _codemod.Apply(Project(Strategy));
        var project = new ProjectSnapshot(ProjectFile, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ProjectFile] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["Harbour.Data/Entities/TideStrategy.cs"] = once.Files["Harbour.Data/Entities/TideStrategy.cs"]!,
            ["Harbour.Data/LogicalCallData.cs"] = once.Files["Harbour.Data/LogicalCallData.cs"]!,
        });

        _codemod.Apply(project).ShouldBeSameAs(ProjectChanges.None);
    }

    [Fact]
    public void Leaves_a_file_that_uses_the_threads_call_context_with_a_note()
    {
        var changes = _codemod.Apply(Project("static class A { static object B => CallContext.GetData(\"b\"); static object C => CallContext.LogicalGetData(\"c\"); }\n"));

        changes.Files.ShouldBeEmpty();
        changes.Notes.ShouldHaveSingleItem().ShouldContain("CallContext.GetData is left");
    }
}
