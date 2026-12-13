using System.Text.RegularExpressions;

namespace Quelvo.Codemods;

/// <summary>
/// Points the EntityClient connection strings in an app's <c>appsettings*.json</c> at <c>Microsoft.Data.SqlClient</c>,
/// for the EDMX models <c>ef6-edmx-provider</c> moved (ADR 0188).
/// </summary>
/// <remarks>
/// <para>A connection string whose <c>metadata=</c> names only moved models (in the project or a project it references,
/// matched by the model's file name) gets <c>provider=Microsoft.Data.SqlClient</c>. The SSDL and the connection string
/// must agree, or EF6 fails at the first query, so a string that names a model left on <c>System.Data.SqlClient</c> is
/// left too.</para>
/// <para>Its <c>provider connection string</c> also gets <c>Encrypt=False</c> when it doesn't set <c>Encrypt</c>:
/// <c>System.Data.SqlClient</c> did not encrypt by default and <c>Microsoft.Data.SqlClient</c> does, which a server
/// without a trusted certificate refuses. That keeps the old behaviour; turning encryption on is the owner's choice.</para>
/// Text edits on the JSON, so its formatting is kept.
/// </remarks>
public sealed partial class Ef6EdmxConnectionStringsCodemod : IProjectCodemod
{
    public string Name => "ef6-edmx-connection-strings";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsSettings(f.Key) && f.Value.Contains($"provider={Ef6EdmxProviderCodemod.OldProvider}", StringComparison.OrdinalIgnoreCase));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var models = project.Files.Concat(project.References.SelectMany(r => r.Files))
            .Where(f => Ef6EdmxProviderCodemod.IsModel(f.Key))
            .GroupBy(f => ModelName(f.Key), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.All(f => Ef6EdmxProviderCodemod.SsdlProvider(f.Value) == Ef6EdmxProviderCodemod.NewProvider),
                StringComparer.OrdinalIgnoreCase);

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, text) in project.Files.Where(f => IsSettings(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var changed = EntityConnectionString().Replace(text, match =>
            {
                var value = match.Value;
                var names = ResourceModel().Matches(value).Select(m => m.Groups["name"].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (names.Count == 0 || !names.All(n => Moved(models, n)) || OldProviderSetting().Match(value) is not { Success: true } provider)
                {
                    return value;
                }

                value = value[..provider.Index] + $"provider={Ef6EdmxProviderCodemod.NewProvider}" + value[(provider.Index + provider.Length)..];
                if (InnerStart().Match(value) is { Success: true } inner
                    && !value[(inner.Index + inner.Length)..].Contains("encrypt", StringComparison.OrdinalIgnoreCase))
                {
                    value = value[..(inner.Index + inner.Length)] + "Encrypt=False;" + value[(inner.Index + inner.Length)..];
                    notes.Add($"{path}: the connection string for {string.Join(", ", names)} keeps System.Data.SqlClient's unencrypted "
                              + "default with Encrypt=False; Microsoft.Data.SqlClient encrypts by default (ADR 0188).");
                }

                return value;
            });
            if (!string.Equals(changed, text, StringComparison.Ordinal))
            {
                files[path] = changed;
            }
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    private static bool IsSettings(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        return name.StartsWith("appsettings", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
    }

    private static string ModelName(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        return name[..name.LastIndexOf('.')];
    }

    /// <summary>
    /// The resource name in <c>res://*/Folder.Model.csdl</c> is the model's file name, after any folder prefix the build
    /// adds for a model in a subfolder.
    /// </summary>
    private static bool Moved(Dictionary<string, bool> models, string resource) =>
        models.Where(m => resource.Equals(m.Key, StringComparison.OrdinalIgnoreCase)
                          || resource.EndsWith("." + m.Key, StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Value)
            .DefaultIfEmpty(false)
            .All(moved => moved);

    /// <summary>A JSON string value holding an EntityClient connection string.</summary>
    [GeneratedRegex(@"(?<="")metadata=(?:[^""\\]|\\.)*(?="")", RegexOptions.IgnoreCase)]
    private static partial Regex EntityConnectionString();

    [GeneratedRegex(@"res://[^/|;]*/(?<name>[^|;]+?)\.(?:csdl|ssdl|msl)", RegexOptions.IgnoreCase)]
    private static partial Regex ResourceModel();

    [GeneratedRegex(@"provider\s*=\s*System\.Data\.SqlClient(?=\s*;)", RegexOptions.IgnoreCase)]
    private static partial Regex OldProviderSetting();

    /// <summary>The opening of the provider connection string, its quote escaped for JSON.</summary>
    [GeneratedRegex(@"provider connection string\s*=\s*(?:\\""|')", RegexOptions.IgnoreCase)]
    private static partial Regex InnerStart();
}
