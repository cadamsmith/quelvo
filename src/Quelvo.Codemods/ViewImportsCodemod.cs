using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// Replaces each <c>Views/Web.config</c> with a <c>_ViewImports.cshtml</c>, and rewrites session reads that a view
/// prints (#26 rank 8; eShop MVC log entry 10; ADR 0044).
/// </summary>
/// <remarks>
/// <para>For every <c>Web.config</c> in a folder named <c>Views</c> (<c>Views</c>, <c>Areas/X/Views</c>, or any other)
/// that has a <c>system.web.webPages.razor</c> section and no <c>_ViewImports.cshtml</c> beside it:</para>
/// <list type="bullet">
/// <item>Writes <c>_ViewImports.cshtml</c> in that folder: one <c>@using</c> per namespace in the Razor
/// <c>&lt;namespaces&gt;</c> list (in order, without duplicates or <c>&lt;remove&gt;</c>d ones), without the
/// ASP.NET MVC 5 namespaces that have no ASP.NET Core counterpart; then <c>Microsoft.AspNetCore.Html</c>
/// (<c>HtmlString</c>, which MVC 5 views got from <c>System.Web</c>), <c>Microsoft.AspNetCore.Http</c> (the session
/// extensions) and the MVC tag helpers.</item>
/// <item>Deletes the <c>Web.config</c>. A note lists anything it held beyond the stock MVC 5 template, and a custom
/// <c>pageBaseType</c>, which becomes an <c>@inherits</c> only once the base class derives from <c>RazorPage</c>.</item>
/// </list>
/// <para>In every <c>.cshtml</c> outside <c>App_Code</c>, <c>HttpContext.Current.Session["X"]</c> and
/// <c>Session["X"]</c> become <c>Context.Session.GetString("X")</c> where the view prints the value: right after
/// <c>@</c>, or alone in an interpolation hole. Other reads (assigned, cast, compared) are left alone with a note,
/// because <c>GetString</c> changes the value's type from <c>object</c> to <c>string</c> and that would compile.</para>
/// <para>In the same views, an <c>@using</c> of one of those template namespaces is deleted: ASP.NET Core's views get
/// MVC's helpers without it, and the namespace is gone.</para>
/// <para>In the same views, an <c>@model HandleErrorInfo</c> line (<c>System.Web.Mvc</c>, fully qualified or not; the
/// MVC 5 template's <c>Views/Shared/Error.cshtml</c>) is deleted when nothing else in the view reads <c>Model</c>.
/// ASP.NET Core has no <c>HandleErrorInfo</c>. A view that reads <c>Model</c> keeps the line, with a note (ADR 0085).</para>
/// </remarks>
public sealed partial class ViewImportsCodemod : IProjectCodemod
{
    private const string RazorSection = "system.web.webPages.razor";
    private const string HttpNamespace = "Microsoft.AspNetCore.Http";

    /// <summary>The namespaces the MVC 5 project template puts in <c>Views/Web.config</c>: dropped without a note.</summary>
    private static readonly HashSet<string> TemplateNamespaces = new(StringComparer.Ordinal)
    {
        "System.Web.Mvc", "System.Web.Mvc.Ajax", "System.Web.Mvc.Html", "System.Web.Optimization", "System.Web.Routing",
    };

    /// <summary>Other namespace roots with no ASP.NET Core version: dropped with a note.</summary>
    private static readonly string[] DroppedRoots = ["System.Web", "Microsoft.Web.Helpers", "Microsoft.Web.Mvc"];

    private static readonly string[] AddedNamespaces = ["Microsoft.AspNetCore.Html", HttpNamespace];

    /// <summary>The tag helpers <c>global-asax-program</c> renders bundles with (ADR 0077).</summary>
    private const string BundleTagHelper = "@addTagHelper *, DragonBundles";

    public string Name => "views-webconfig-to-viewimports";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsViewsConfig(f.Key) || (IsView(f.Key) && (SessionRead().IsMatch(f.Value) || HandleErrorModel().IsMatch(f.Value) || TemplateUsing().IsMatch(f.Value)))
                               || NeedsBundleTagHelper(project, f.Key, f.Value));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var changes = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();

        foreach (var (path, text) in project.Files.Where(f => IsViewsConfig(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var folder = path[..(path.LastIndexOf('/') + 1)];
            var imports = folder + "_ViewImports.cshtml";
            if (project.Files.Keys.Any(k => k.Equals(imports, StringComparison.OrdinalIgnoreCase))
                || Load(text) is not { } root
                || root.Element(RazorSection) is not { } razor)
            {
                continue;
            }

            changes[imports] = ViewImports(path, razor, Newline(text), notes, UsesBundleTags(project, folder));
            changes[path] = null;
            if (Leftovers(root) is { Count: > 0 } leftovers)
            {
                notes.Add($"{path}: also held {string.Join(", ", leftovers)}. Deleted with the file; nothing on ASP.NET Core reads it.");
            }
        }

        // A _ViewImports.cshtml that was already there gets the bundle tag helpers its views now use.
        foreach (var (path, text) in project.Files.Where(f => NeedsBundleTagHelper(project, f.Key, f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var newline = Newline(text);
            changes[path] = text + (text.Length == 0 || text.EndsWith('\n') ? "" : newline) + BundleTagHelper + newline;
        }

        // Keys some C# code already stores as text, as global-asax-program writes Session_Start (ADR 0080).
        var storedAsText = project.Files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => SetStringKey().Matches(f.Value).Select(m => m.Groups["key"].Value))
            .ToHashSet(StringComparer.Ordinal);
        foreach (var (path, text) in project.Files.Where(f => IsView(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var view = DropHandleErrorModel(path, text, notes) ?? text;
            if (TemplateUsing().IsMatch(view))
            {
                // A view's own @using of a template namespace: ASP.NET Core's views import MVC's helpers without one.
                view = TemplateUsing().Replace(view, m => m.Groups["bom"].Value);
            }

            if (RewriteSession(path, view, notes, storedAsText) is { } rewritten)
            {
                if (!HasHttpImport(path, rewritten, project, changes))
                {
                    // After a byte order mark, if the caller left one in.
                    var bom = rewritten.StartsWith('\uFEFF') ? 1 : 0;
                    rewritten = rewritten.Insert(bom, $"@using {HttpNamespace}{Newline(text)}");
                }

                view = rewritten;
            }

            if (!ReferenceEquals(view, text))
            {
                changes[path] = view;
            }
        }

        return changes.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(changes, notes);
    }

    private static string ViewImports(string path, XElement razor, string newline, List<string> notes, bool bundleTags)
    {
        var pages = razor.Element("pages");
        var kept = new List<string>();
        var dropped = new List<string>();
        foreach (var entry in pages?.Element("namespaces")?.Elements() ?? [])
        {
            var name = entry.Attribute("namespace")?.Value.Trim() ?? "";
            switch (entry.Name.LocalName)
            {
                case "clear":
                    kept.Clear();
                    break;
                case "remove":
                    kept.Remove(name);
                    break;
                case "add" when name.Length == 0 || kept.Contains(name) || dropped.Contains(name):
                    break;
                case "add" when IsDropped(name):
                    dropped.Add(name);
                    break;
                case "add":
                    kept.Add(name);
                    break;
            }
        }

        if (dropped.Where(n => !TemplateNamespaces.Contains(n)).ToList() is { Count: > 0 } unusual)
        {
            notes.Add($"{path}: dropped {string.Join(", ", unusual)} from the view namespaces: no ASP.NET Core version. Views that use it no longer compile.");
        }

        if (pages?.Attribute("pageBaseType")?.Value is { } baseType && !IsTemplateBaseType(baseType))
        {
            notes.Add($"{path}: views derived from {baseType.Split(',')[0].Trim()}. Add `@inherits` to the new _ViewImports.cshtml once that class derives from RazorPage<TModel>.");
        }

        var lines = new List<string> { "@* Was the <namespaces> list in this folder's Web.config. *@" };
        lines.AddRange(kept.Concat(AddedNamespaces.Where(a => !kept.Contains(a))).Select(n => $"@using {n}"));
        lines.Add("@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers");
        if (bundleTags)
        {
            lines.Add(BundleTagHelper);
        }
        return string.Join(newline, lines) + newline;
    }

    /// <summary>Paths of the elements beyond what the MVC 5 template puts in <c>Views/Web.config</c>.</summary>
    private static List<string> Leftovers(XElement root)
    {
        var leftovers = new List<string>();
        foreach (var section in root.Elements())
        {
            var name = section.Name.LocalName;
            var known = name switch
            {
                "configSections" or RazorSection => null,
                "appSettings" => section.Elements().Where(e => e.Attribute("key")?.Value != "webpages:Enabled"),
                "system.webServer" => section.Elements().Where(e => e.Name.LocalName != "handlers"
                    || e.Elements().Any(h => h.Attribute("name")?.Value != "BlockViewHandler")),
                "system.web" => section.Elements().Where(e => e.Name.LocalName != "compilation"),
                _ => [section],
            };

            if (known is null)
            {
                continue;
            }

            leftovers.AddRange(known.Select(e => e == section ? name : $"{name}/{e.Name.LocalName}{KeyOf(e)}"));
        }

        return leftovers.Distinct().ToList();
    }

    private static string KeyOf(XElement e) => e.Attribute("key")?.Value is { } key ? $" ({key})" : "";

    /// <summary>
    /// The view without its <c>@model HandleErrorInfo</c> line when nothing else in it reads <c>Model</c>; otherwise null,
    /// with a note when the view reads it.
    /// </summary>
    private static string? DropHandleErrorModel(string path, string text, List<string> notes)
    {
        if (!HandleErrorModel().IsMatch(text))
        {
            return null;
        }

        var dropped = HandleErrorModel().Replace(text, m => m.Groups["bom"].Value);
        if (ModelRead().IsMatch(dropped))
        {
            notes.Add($"{path}: reads Model as HandleErrorInfo, which ASP.NET Core does not have. Left `@model` alone: "
                      + "take the exception from Context.Features.Get<IExceptionHandlerPathFeature>() (Error, Path, and RouteValues "
                      + "for the controller and action) once UseExceptionHandler is wired.");
            return null;
        }

        return dropped;
    }

    private static string? RewriteSession(string path, string text, List<string> notes, HashSet<string> storedAsText)
    {
        var builder = new StringBuilder();
        var last = 0;
        var left = new List<string>();
        var printed = new List<string>();
        foreach (Match match in SessionRead().Matches(text))
        {
            var key = match.Groups["key"].Value;
            if (!IsPrinted(text, match))
            {
                left.Add(key);
                continue;
            }

            printed.Add(key);
            builder.Append(text, last, match.Index - last).Append($"Context.Session.GetString(\"{key}\")");
            last = match.Index + match.Length;
        }

        if (left.Count > 0)
        {
            notes.Add($"{path}: left session reads of {string.Join(", ", left.Distinct().Select(k => $"\"{k}\""))} alone. "
                + "On ASP.NET Core a session holds strings, numbers or bytes, not objects; read it with the matching ISession method.");
        }

        if (last == 0)
        {
            return null;
        }

        if (printed.Distinct().Where(k => !storedAsText.Contains(k)).ToList() is { Count: > 0 } unstored)
        {
            notes.Add($"{path}: reads session {string.Join(", ", unstored.Select(k => $"\"{k}\""))} with GetString. The code that stores it must use Session.SetString (MVC 5 stored any object).");
        }

        return builder.Append(text, last, text.Length - last).ToString();
    }

    /// <summary>A read whose value the view writes out as text: <c>@Session["X"]</c> or <c>{Session["X"]}</c>.</summary>
    private static bool IsPrinted(string text, Match match)
    {
        var before = match.Index > 0 ? text[match.Index - 1] : '\0';
        var end = match.Index + match.Length;
        var after = end < text.Length ? text[end] : '\0';
        return before switch
        {
            '@' => after is not ('.' or '[' or '(' or '?' or '!'),
            '{' => after is '}',
            _ => false,
        };
    }

    /// <summary>Whether the rewritten view sees <c>Microsoft.AspNetCore.Http</c>, from itself or a <c>_ViewImports.cshtml</c> above it.</summary>
    private static bool HasHttpImport(string path, string view, ProjectSnapshot project, Dictionary<string, string?> changes)
    {
        if (ImportsHttp(view))
        {
            return true;
        }

        for (var folder = path[..(path.LastIndexOf('/') + 1)]; ; folder = folder[..(folder[..^1].LastIndexOf('/') + 1)])
        {
            var imports = folder + "_ViewImports.cshtml";
            var text = changes.TryGetValue(imports, out var changed) ? changed
                : project.Files.FirstOrDefault(f => f.Key.Equals(imports, StringComparison.OrdinalIgnoreCase)).Value;
            if (text is not null && ImportsHttp(text))
            {
                return true;
            }

            if (folder.Length == 0)
            {
                return false;
            }
        }
    }

    private static bool ImportsHttp(string text) =>
        text.Split('\n').Any(l => l.Trim() is var t && t.StartsWith("@using", StringComparison.Ordinal) && t[6..].Trim().TrimEnd(';') == HttpNamespace);

    /// <summary>A view under <paramref name="folder"/> renders a DragonBundles tag.</summary>
    private static bool UsesBundleTags(ProjectSnapshot project, string folder) =>
        project.Files.Any(f => IsView(f.Key) && f.Key.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
                               && (f.Value.Contains("<script-bundle", StringComparison.Ordinal) || f.Value.Contains("<style-bundle", StringComparison.Ordinal)));

    /// <summary>A <c>Views/_ViewImports.cshtml</c> without the bundle tag helpers, while its views use them.</summary>
    private static bool NeedsBundleTagHelper(ProjectSnapshot project, string path, string text)
    {
        var parts = path.Split('/');
        return parts.Length >= 2 && parts[^1].Equals("_ViewImports.cshtml", StringComparison.OrdinalIgnoreCase)
            && parts[^2].Equals("Views", StringComparison.OrdinalIgnoreCase)
            && !text.Contains(BundleTagHelper, StringComparison.Ordinal)
            && UsesBundleTags(project, path[..(path.LastIndexOf('/') + 1)]);
    }

    private static bool IsViewsConfig(string path)
    {
        var parts = path.Split('/');
        return parts.Length >= 2
            && parts[^1].Equals("web.config", StringComparison.OrdinalIgnoreCase)
            && parts[^2].Equals("Views", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsView(string path) =>
        path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase)
        && !path.Split('/').Any(p => p.Equals("App_Code", StringComparison.OrdinalIgnoreCase));

    private static bool IsDropped(string name) =>
        DroppedRoots.Any(r => name == r || name.StartsWith(r + ".", StringComparison.Ordinal));

    private static bool IsTemplateBaseType(string baseType) =>
        baseType.Split(',')[0].Trim() is "System.Web.Mvc.WebViewPage" or "System.Web.Mvc.WebViewPage`1";

    private static string Newline(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static XElement? Load(string text)
    {
        try
        {
            return XDocument.Parse(text.TrimStart('﻿')).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>A whole <c>@using</c> line in a view for one of <see cref="TemplateNamespaces"/>, with its line ending.</summary>
    [GeneratedRegex(@"^(?<bom>\uFEFF?)[ \t]*@using[ \t]+(?:System\.Web\.Mvc|System\.Web\.Mvc\.Ajax|System\.Web\.Mvc\.Html|System\.Web\.Optimization|System\.Web\.Routing)[ \t]*;?[ \t]*(?:\r?\n|$)", RegexOptions.Multiline)]
    private static partial Regex TemplateUsing();

    /// <summary><c>HttpContext.Current.Session["X"]</c> or a bare <c>Session["X"]</c>, with a plain string literal key.</summary>
    [GeneratedRegex("""(?<![\w.])(?:HttpContext\.Current\.)?Session\["(?<key>[^"\\\r\n]+)"\]""")]
    private static partial Regex SessionRead();

    /// <summary>
    /// A whole <c>@model HandleErrorInfo</c> line, fully qualified or not, with its line ending. A byte order mark before
    /// it is captured so it can be kept.
    /// </summary>
    [GeneratedRegex(@"^(?<bom>\uFEFF?)[ \t]*@model[ \t]+(?:global::)?(?:System\.Web\.Mvc\.)?HandleErrorInfo[ \t]*(?:\r?\n|$)", RegexOptions.Multiline)]
    private static partial Regex HandleErrorModel();

    /// <summary><c>Model</c> as a word: <c>@Model.Exception</c>, <c>ViewData.Model</c>. Not the <c>@model</c> directive.</summary>
    [GeneratedRegex(@"\bModel\b")]
    private static partial Regex ModelRead();

    /// <summary><c>.SetString("X", ...)</c>: a session key stored as text.</summary>
    [GeneratedRegex("""\.SetString\(\s*"(?<key>[^"\\\r\n]+)"\s*,""")]
    private static partial Regex SetStringKey();
}
