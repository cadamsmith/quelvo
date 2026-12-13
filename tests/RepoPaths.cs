namespace Quelvo.TestSupport;

/// <summary>Finds repo folders from a test's output directory. Linked into every test project.</summary>
internal static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    public static string Fixtures => Path.Combine(Root, "tests", "fixtures");

    /// <summary>One synthetic app under tests/fixtures, e.g. "LegacyShop".</summary>
    public static string Fixture(string name) => Path.Combine(Fixtures, name);

    public static string Recipes => Path.Combine(Root, "recipes");

    public static string Manifests => Path.Combine(Root, "evals", "manifests");

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Quelvo.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Could not find Quelvo.slnx above " + AppContext.BaseDirectory);
    }
}
