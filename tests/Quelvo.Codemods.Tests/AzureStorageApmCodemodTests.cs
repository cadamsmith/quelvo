namespace Quelvo.Codemods.Tests;

public class AzureStorageApmCodemodTests
{
    private static readonly string FixtureDir = Path.Combine(AppContext.BaseDirectory, "Fixtures", "AzureStorageApm");
    private readonly AzureStorageApmCodemod _codemod = new();

    private static CodemodFile Fixture(string name) => new("ManifestStore.cs", File.ReadAllText(Path.Combine(FixtureDir, name)));

    private const string Head = "using System.Threading.Tasks;\nusing Microsoft.WindowsAzure.Storage.Queue;\nclass C { ";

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

    [Theory]
    // A non-null state, receivers that differ, an operation and its End that don't match.
    [InlineData("Task P(CloudQueue q, CloudQueueMessage m) => Task.Factory.FromAsync(q.BeginAddMessage, q.EndAddMessage, m, this);")]
    [InlineData("Task P(CloudQueue q, CloudQueue r, CloudQueueMessage m) => Task.Factory.FromAsync(q.BeginAddMessage, r.EndAddMessage, m, null);")]
    [InlineData("Task P(CloudQueue q, CloudQueueMessage m) => Task.Factory.FromAsync(q.BeginAddMessage, q.EndDeleteMessage, m, null);")]
    // Not one of the SDK's operations.
    [InlineData("Task P(IHttpAsyncHandler h, object c) => Task.Factory.FromAsync(h.BeginProcessRequest, h.EndProcessRequest, c, null);")]
    public void Leaves_what_is_not_an_Azure_Storage_pair(string member)
    {
        var file = new CodemodFile("C.cs", Head + member + " }\n");

        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Leaves_a_file_without_the_SDK()
    {
        var file = new CodemodFile("C.cs", "using System.Threading.Tasks;\nclass C { Task P(Q q) => Task.Factory.FromAsync(q.BeginExists, q.EndExists, null); }\n");

        _codemod.CanApply(file).ShouldBeFalse();
        _codemod.Apply(file).ShouldBeSameAs(file);
    }

    [Fact]
    public void Rewrites_a_method_group_pair_with_arguments()
    {
        var file = new CodemodFile("C.cs", Head + "Task P(CloudQueue q, CloudQueueMessage m) => Task.Factory.FromAsync(q.BeginAddMessage, q.EndAddMessage, m, null); }\n");

        _codemod.Apply(file).Content.ShouldBe(Head + "Task P(CloudQueue q, CloudQueueMessage m) => q.AddMessageAsync(m); }\n");
    }
}
