using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a project that calls <c>Html.EnumDropDownListFor(m => m.X, ...)</c> that helper again. MVC 5 had it; ASP.NET Core
/// has only <c>DropDownListFor</c> and <c>GetEnumSelectList</c>.
/// </summary>
/// <remarks>
/// <para>The helper builds the list as MVC 5's <c>EnumHelper.GetSelectList</c> did: an empty first option when the
/// property is a nullable enum, then one option per field, its value the number and its text the field's
/// <c>[Display(Name)]</c> or its name. An option label takes the empty option's place, or comes first when there is none.
/// It then calls <c>DropDownListFor</c>, which selects the model's value. MVC 5's overloads with an option label and
/// <c>htmlAttributes</c> as an object or a dictionary are kept. A model value that is not one of the fields is no
/// longer round-tripped as an empty-text option.</para>
/// <para>In a web project, or a class library on ASP.NET Core's shared framework, that is not a test project. The
/// project gets <c>HtmlHelpers/EnumDropDownListExtensions.cs</c> in <c>{RootNamespace}.HtmlHelpers</c>; each C# file that
/// calls it gets <c>using</c> it, and the <c>_ViewImports.cshtml</c> over each view that does gets <c>@using</c> it.
/// A project's own <c>EnumDropDownListFor</c> overloads stay: they take a list of values, which these do not.</para>
/// </remarks>
public sealed partial class EnumDropDownListShimCodemod : IProjectCodemod
{
    private const string Folder = "HtmlHelpers";
    private const string Marker = "Was MVC 5's Html.EnumDropDownListFor";

    public string Name => "enum-dropdownlist-shim";

    public bool CanApply(ProjectSnapshot project) =>
        HttpExceptionShimCodemod.OnAspNetCore(project)
        && project.Files.Any(f => IsCandidate(f.Key, f.Value));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = ConfigurationStaticAccessorCodemod.Folder(project);
        var shimPath = $"{folder}{Folder}/EnumDropDownListExtensions.cs";
        var shimNamespace = $"{ConfigurationStaticAccessorCodemod.RootNamespace(project)}.{Folder}";
        var exists = project.Files.TryGetValue(shimPath, out var existing);
        if (exists && !existing!.Contains(Marker, StringComparison.Ordinal))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: EnumDropDownListFor is left: the project has its own file {shimPath}."]);
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var views = new List<string>();
        string? newline = null;
        foreach (var (path, content) in project.Files.Where(f => f.Key != shimPath && IsCandidate(f.Key, f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            newline ??= ConstructorInjection.NewlineOf(content);
            if (!IsCSharp(path))
            {
                views.Add(path);
                continue;
            }

            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            if (root.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(IsCall)
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), shimNamespace) is { } usings)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, [usings]);
            }
        }

        foreach (var imports in views.Select(v => WebGridShimCodemod.ImportsFor(project, folder, v)).Distinct(StringComparer.Ordinal))
        {
            var text = files.TryGetValue(imports, out var changed) && changed is not null ? changed
                : project.Files.TryGetValue(imports, out var current) ? current : null;
            if (WebGridShimCodemod.WithUsing(text, shimNamespace, newline ?? "\n") is { } updated)
            {
                files[imports] = updated;
            }
        }

        if (!exists && (files.Count > 0 || views.Count > 0))
        {
            files[shimPath] = ShimText(shimNamespace, newline ?? "\n");
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
    }

    /// <summary>A call with the expression first, as MVC 5's overloads took it; a project's own take more.</summary>
    private static bool IsCall(InvocationExpressionSyntax call) =>
        call is { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "EnumDropDownListFor" }, ArgumentList.Arguments: [{ Expression: LambdaExpressionSyntax }, ..] };

    private static bool IsCandidate(string path, string content) =>
        (IsCSharp(path) || path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase))
        && !content.Contains(Marker, StringComparison.Ordinal)
        && Call().IsMatch(content);

    private static bool IsCSharp(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static string ShimText(string ns, string newline) => string.Join(newline,
    [
        "#nullable disable",
        "",
        "using System;",
        "using System.Collections.Generic;",
        "using System.ComponentModel.DataAnnotations;",
        "using System.Globalization;",
        "using System.Linq.Expressions;",
        "using System.Reflection;",
        "using Microsoft.AspNetCore.Html;",
        "using Microsoft.AspNetCore.Mvc.Rendering;",
        "",
        $"namespace {ns}",
        "{",
        "    /// <summary>",
        $"    /// {Marker}: a drop-down of an enum property's values, built as MVC 5 built it. ASP.NET Core has",
        "    /// DropDownListFor and GetEnumSelectList, not this helper.",
        "    /// </summary>",
        "    internal static class EnumDropDownListExtensions",
        "    {",
        "        public static IHtmlContent EnumDropDownListFor<TModel, TEnum>(this IHtmlHelper<TModel> html, Expression<Func<TModel, TEnum>> expression) =>",
        "            html.EnumDropDownListFor(expression, null, null);",
        "",
        "        public static IHtmlContent EnumDropDownListFor<TModel, TEnum>(this IHtmlHelper<TModel> html, Expression<Func<TModel, TEnum>> expression, object htmlAttributes) =>",
        "            html.EnumDropDownListFor(expression, null, htmlAttributes);",
        "",
        "        public static IHtmlContent EnumDropDownListFor<TModel, TEnum>(this IHtmlHelper<TModel> html, Expression<Func<TModel, TEnum>> expression, string optionLabel) =>",
        "            html.EnumDropDownListFor(expression, optionLabel, null);",
        "",
        "        public static IHtmlContent EnumDropDownListFor<TModel, TEnum>(this IHtmlHelper<TModel> html, Expression<Func<TModel, TEnum>> expression, string optionLabel, object htmlAttributes)",
        "        {",
        "            var type = typeof(TEnum);",
        "            var enumType = Nullable.GetUnderlyingType(type) ?? type;",
        "            if (!enumType.IsEnum || enumType.IsDefined(typeof(FlagsAttribute), false))",
        "            {",
        "                throw new ArgumentException($\"{type.FullName} is not an enum without [Flags].\", nameof(expression));",
        "            }",
        "",
        "            var items = new List<SelectListItem>();",
        "            if (enumType != type)",
        "            {",
        "                // A nullable enum's empty option, for null.",
        "                items.Add(new SelectListItem(string.Empty, string.Empty));",
        "            }",
        "",
        "            foreach (var field in enumType.GetFields(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.Static))",
        "            {",
        "                var name = field.GetCustomAttribute<DisplayAttribute>(false)?.GetName();",
        "                var value = Convert.ToString(field.GetRawConstantValue(), CultureInfo.InvariantCulture);",
        "                items.Add(new SelectListItem(string.IsNullOrEmpty(name) ? field.Name : name, value));",
        "            }",
        "",
        "            if (!string.IsNullOrEmpty(optionLabel) && items.Count != 0 && items[0].Text.Length == 0)",
        "            {",
        "                items[0].Text = optionLabel;",
        "                optionLabel = null;",
        "            }",
        "",
        "            return html.DropDownListFor(expression, items, optionLabel, htmlAttributes);",
        "        }",
        "    }",
        "}",
        "",
    ]);

    [GeneratedRegex(@"\.EnumDropDownListFor\(")]
    private static partial Regex Call();
}
