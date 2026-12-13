using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// Gives a web project whose views used the MvcCheckBoxList package (dropped by <c>package-map</c>, ADR 0204) its own
/// <c>CheckBoxListFor</c> with a <c>Position</c>, rendering the package's markup on ASP.NET Core (ADR 0211). Views stay
/// as they are.
/// </summary>
/// <remarks>
/// <para>The project gets <c>MvcCheckBoxList.cs</c>: the <c>Position</c> enum in <c>MvcCheckBoxList.Model</c>, so a
/// view's <c>@using MvcCheckBoxList.Model</c> still resolves, and the two <c>CheckBoxListFor(name, source, value, text,
/// selected, Position)</c> overloads (selected values, or a selected test per item) as extension methods on
/// <c>IHtmlHelper&lt;TModel&gt;</c> in the global namespace, where the package had them. Each item is an
/// <c>input type="checkbox"</c> named for the property, so it binds to the same array, then its <c>label</c>, then
/// <c>&lt;br/&gt;</c> (vertical) or <c> &amp;nbsp; </c> (horizontal); right-to-left puts the label first in a
/// right-aligned <c>div</c>. An empty source renders <c>No Records...</c>.</para>
/// <para>Accepted differences, each visible in a replay: an id's number counts from 0 on each request, where the
/// package's counter ran for the life of the process; label text is HTML-encoded, where the package wrote it raw; the
/// list property's unobtrusive validation attributes are not rendered. The package's other overloads
/// (<c>HtmlListInfo</c>, HTML attributes, disabled values) are not written, so a call to one fails to compile and
/// points at itself. A project with its own <c>MvcCheckBoxList.cs</c> or <c>MvcCheckBoxListExtensions</c> is left with
/// a note.</para>
/// </remarks>
public sealed class MvcCheckBoxListShimCodemod : IProjectCodemod
{
    private const string TypeFile = "MvcCheckBoxList.cs";
    private const string Type = "MvcCheckBoxListExtensions";
    private const string Marker = "(ADR 0211)";

    public string Name => "mvc-checkbox-list-shim";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)
        && project.Files.Any(f => f.Key.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) && UsesPackage(f.Value));

    private static bool UsesPackage(string view) =>
        view.Contains("MvcCheckBoxList", StringComparison.Ordinal) || view.Contains(".CheckBoxListFor(", StringComparison.Ordinal);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var typePath = ConfigurationStaticAccessorCodemod.Folder(project) + TypeFile;
        if (project.Files.TryGetValue(typePath, out var existing))
        {
            return existing.Contains(Marker, StringComparison.Ordinal)
                ? ProjectChanges.None
                : new ProjectChanges(new Dictionary<string, string?>(), [$"{project.ProjectFile}: CheckBoxListFor is left: the project already has a file named {TypeFile}."]);
        }

        if (project.Files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && f.Value.Contains(Type, StringComparison.Ordinal))
            .Any(f => CSharpSyntaxTree.ParseText(f.Value).GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => t.Identifier.ValueText == Type)))
        {
            return new ProjectChanges(new Dictionary<string, string?>(), [$"{project.ProjectFile}: CheckBoxListFor is left: the project already has a type named {Type}."]);
        }

        return new ProjectChanges(new Dictionary<string, string?> { [typePath] = TypeText(ConstructorInjection.NewlineOf(project.ProjectText)) }, []);
    }

    private static string TypeText(string newline)
    {
        string[] lines =
        [
            "#nullable disable",
            "",
            "using System;",
            "using System.Collections.Generic;",
            "using System.Data;",
            "using System.IO;",
            "using System.Linq;",
            "using System.Linq.Expressions;",
            "using System.Text.Encodings.Web;",
            "using Microsoft.AspNetCore.Html;",
            "using Microsoft.AspNetCore.Mvc.Rendering;",
            "using Microsoft.AspNetCore.Mvc.ViewFeatures;",
            "using MvcCheckBoxList.Model;",
            "",
            "namespace MvcCheckBoxList.Model",
            "{",
            $"    /// <summary>Was the MvcCheckBoxList package's Position {Marker}.</summary>",
            "    public enum Position",
            "    {",
            "        Horizontal,",
            "        Vertical,",
            "        Horizontal_RightToLeft,",
            "        Vertical_RightToLeft,",
            "    }",
            "}",
            "",
            "/// <summary>",
            $"/// Was the MvcCheckBoxList package's CheckBoxListFor with a Position {Marker}, in the global namespace as the",
            "/// package had it. It renders the package's markup, except that ids count from 0 on each request and label text is",
            "/// HTML-encoded.",
            "/// </summary>",
            $"public static class {Type}",
            "{",
            "    private const string CounterKey = \"MvcCheckBoxList.Counter\";",
            "",
            "    public static IHtmlContent CheckBoxListFor<TModel, TProperty, TItem, TValue, TKey>(this IHtmlHelper<TModel> htmlHelper,",
            "        Expression<Func<TModel, TProperty>> listNameExpr, Expression<Func<TModel, IEnumerable<TItem>>> sourceDataExpr,",
            "        Expression<Func<TItem, TValue>> valueExpr, Expression<Func<TItem, TKey>> textToDisplayExpr,",
            "        Expression<Func<TModel, IEnumerable<TItem>>> selectedValuesExpr, Position position)",
            "    {",
            "        var valueOf = valueExpr.Compile();",
            "        var selectedValues = selectedValuesExpr?.Compile();",
            "        return Render(htmlHelper, listNameExpr, sourceDataExpr, valueOf, textToDisplayExpr, position, model =>",
            "        {",
            "            var selected = selectedValues?.Invoke(model)?.Select(v => valueOf(v).ToString()).ToList() ?? new List<string>();",
            "            return item => selected.Contains(valueOf(item).ToString());",
            "        });",
            "    }",
            "",
            "    public static IHtmlContent CheckBoxListFor<TModel, TProperty, TItem, TValue, TKey>(this IHtmlHelper<TModel> htmlHelper,",
            "        Expression<Func<TModel, TProperty>> listNameExpr, Expression<Func<TModel, IEnumerable<TItem>>> sourceDataExpr,",
            "        Expression<Func<TItem, TValue>> valueExpr, Expression<Func<TItem, TKey>> textToDisplayExpr,",
            "        Expression<Func<TItem, bool>> selectedValueExpr, Position position)",
            "    {",
            "        var isSelected = selectedValueExpr?.Compile();",
            "        return Render(htmlHelper, listNameExpr, sourceDataExpr, valueExpr.Compile(), textToDisplayExpr, position,",
            "            _ => item => isSelected != null && isSelected(item));",
            "    }",
            "",
            "    private static IHtmlContent Render<TModel, TProperty, TItem, TValue, TKey>(IHtmlHelper<TModel> htmlHelper,",
            "        Expression<Func<TModel, TProperty>> listNameExpr, Expression<Func<TModel, IEnumerable<TItem>>> sourceDataExpr,",
            "        Func<TItem, TValue> valueOf, Expression<Func<TItem, TKey>> textToDisplayExpr, Position position,",
            "        Func<TModel, Func<TItem, bool>> selection)",
            "    {",
            "        if (sourceDataExpr == null || sourceDataExpr.Body.ToString() == \"null\")",
            "        {",
            "            return new HtmlString(\"No Records...\");",
            "        }",
            "",
            "        var model = htmlHelper.ViewData.Model;",
            "        if (model == null)",
            "        {",
            "            throw new NoNullAllowedException(\"View Model cannot be null! Please make sure your View Model is created and passed to this View\");",
            "        }",
            "",
            "        var name = htmlHelper.NameFor(listNameExpr);",
            "        if (string.IsNullOrEmpty(name))",
            "        {",
            "            throw new ArgumentException(\"Name of the CheckBoxList cannot be null or empty\", nameof(listNameExpr));",
            "        }",
            "",
            "        var items = sourceDataExpr.Compile()(model).ToList();",
            "        var textOf = textToDisplayExpr.Compile();",
            "        var isSelected = selection(model);",
            "        if (items.Count == 0)",
            "        {",
            "            return new HtmlString(\"No Records...\");",
            "        }",
            "",
            "        var rightToLeft = position is Position.Horizontal_RightToLeft or Position.Vertical_RightToLeft;",
            "        var separator = position is Position.Vertical or Position.Vertical_RightToLeft ? \"<br/>\" : \" &nbsp; \";",
            "        var id = TagBuilder.CreateSanitizedId(name, \"_\");",
            "        var invalid = htmlHelper.ViewData.ModelState.TryGetValue(name, out var state) && state.Errors.Count > 0;",
            "        var requestItems = htmlHelper.ViewContext.HttpContext.Items;",
            "        using var writer = new StringWriter();",
            "        if (rightToLeft)",
            "        {",
            "            writer.Write(\"<div style=\\\"text-align: right;\\\">\");",
            "        }",
            "",
            "        foreach (var item in items)",
            "        {",
            "            var counter = requestItems.TryGetValue(CounterKey, out var last) ? (int)last + 1 : 0;",
            "            requestItems[CounterKey] = counter;",
            "            var itemId = id + counter;",
            "            var input = new TagBuilder(\"input\") { TagRenderMode = TagRenderMode.SelfClosing };",
            "            if (isSelected(item))",
            "            {",
            "                input.MergeAttribute(\"checked\", \"checked\");",
            "            }",
            "",
            "            input.MergeAttribute(\"type\", \"checkbox\");",
            "            input.MergeAttribute(\"value\", valueOf(item).ToString());",
            "            input.MergeAttribute(\"name\", name);",
            "            input.MergeAttribute(\"id\", itemId);",
            "            if (invalid)",
            "            {",
            "                input.AddCssClass(HtmlHelper.ValidationInputCssClassName);",
            "            }",
            "",
            "            var label = new TagBuilder(\"label\");",
            "            label.MergeAttribute(\"for\", itemId);",
            "            label.InnerHtml.Append(textOf(item).ToString());",
            "            if (rightToLeft)",
            "            {",
            "                label.WriteTo(writer, HtmlEncoder.Default);",
            "                input.WriteTo(writer, HtmlEncoder.Default);",
            "            }",
            "            else",
            "            {",
            "                input.WriteTo(writer, HtmlEncoder.Default);",
            "                label.WriteTo(writer, HtmlEncoder.Default);",
            "            }",
            "",
            "            writer.Write(separator);",
            "        }",
            "",
            "        if (rightToLeft)",
            "        {",
            "            writer.Write(\"</div>\");",
            "        }",
            "",
            "        return new HtmlString(writer.ToString());",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }
}
