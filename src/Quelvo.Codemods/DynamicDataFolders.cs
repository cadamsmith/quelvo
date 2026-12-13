namespace Quelvo.Codemods;

/// <summary>
/// Finds an ASP.NET Dynamic Data folder in a project (ADR 0224): a folder with a <c>PageTemplates</c> subfolder holding
/// <c>.aspx</c> pages and a <c>FieldTemplates</c> subfolder holding <c>.ascx</c> controls, the layout Dynamic Data
/// requires wherever <c>MetaModel.DynamicDataFolderVirtualPath</c> points (<c>~/DynamicData</c> by default). Shared by
/// the scan, which reports it, and <c>dynamic-data-not-migrated</c>, which keeps it out of the build, so both agree.
/// </summary>
public static class DynamicDataFolders
{
    /// <summary>
    /// The Dynamic Data folders among <paramref name="paths"/> (relative, '/' or '\' separators), each as a relative path
    /// with '/' separators and no trailing slash ("" for the project folder itself), in order.
    /// </summary>
    public static IReadOnlyList<string> Find(IEnumerable<string> paths)
    {
        var pages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths)
        {
            var path = raw.Replace('\\', '/');
            if (Parent(path, "PageTemplates", ".aspx") is { } page)
            {
                pages.Add(page);
            }
            else if (Parent(path, "FieldTemplates", ".ascx") is { } field)
            {
                fields.Add(field);
            }
        }

        return [.. pages.Where(fields.Contains).Order(StringComparer.Ordinal)];
    }

    /// <summary>Whether <paramref name="path"/> is inside one of <paramref name="folders"/>.</summary>
    public static bool Contains(IReadOnlyList<string> folders, string path)
    {
        path = path.Replace('\\', '/');
        return folders.Any(f => f.Length == 0 || path.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The folder above <c>&lt;folder&gt;/&lt;subfolder&gt;/x&lt;extension&gt;</c>, or null.</summary>
    private static string? Parent(string path, string subfolder, string extension)
    {
        if (!path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var file = path.LastIndexOf('/');
        if (file < 0)
        {
            return null;
        }

        var directory = path[..file];
        var name = directory.LastIndexOf('/');
        return string.Equals(directory[(name + 1)..], subfolder, StringComparison.OrdinalIgnoreCase)
            ? (name < 0 ? "" : directory[..name])
            : null;
    }
}
