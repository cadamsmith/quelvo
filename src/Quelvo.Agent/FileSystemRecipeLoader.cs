namespace Quelvo.Agent;

/// <summary>Loads <c>*.md</c> recipes from a directory (the repo's <c>recipes/</c> folder).</summary>
public sealed class FileSystemRecipeLoader(string directory) : IRecipeLoader
{
    public IReadOnlyList<Recipe> LoadAll() =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "*.md")
                .Where(f => !Path.GetFileName(f).Equals("README.md", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .Select(Load)
                .ToList()
            : [];

    public Recipe? Find(string name) =>
        LoadAll().FirstOrDefault(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static Recipe Load(string file)
    {
        var markdown = File.ReadAllText(file);
        var name = Path.GetFileNameWithoutExtension(file);
        var title = markdown.Split('\n')
            .FirstOrDefault(l => l.StartsWith("# ", StringComparison.Ordinal))?[2..].Trim() ?? name;
        return new Recipe(name, title, markdown);
    }
}
