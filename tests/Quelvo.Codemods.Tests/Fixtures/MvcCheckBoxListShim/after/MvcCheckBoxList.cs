#nullable disable

using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using MvcCheckBoxList.Model;

namespace MvcCheckBoxList.Model
{
    /// <summary>Was the MvcCheckBoxList package's Position (ADR 0211).</summary>
    public enum Position
    {
        Horizontal,
        Vertical,
        Horizontal_RightToLeft,
        Vertical_RightToLeft,
    }
}

/// <summary>
/// Was the MvcCheckBoxList package's CheckBoxListFor with a Position (ADR 0211), in the global namespace as the
/// package had it. It renders the package's markup, except that ids count from 0 on each request and label text is
/// HTML-encoded.
/// </summary>
public static class MvcCheckBoxListExtensions
{
    private const string CounterKey = "MvcCheckBoxList.Counter";

    public static IHtmlContent CheckBoxListFor<TModel, TProperty, TItem, TValue, TKey>(this IHtmlHelper<TModel> htmlHelper,
        Expression<Func<TModel, TProperty>> listNameExpr, Expression<Func<TModel, IEnumerable<TItem>>> sourceDataExpr,
        Expression<Func<TItem, TValue>> valueExpr, Expression<Func<TItem, TKey>> textToDisplayExpr,
        Expression<Func<TModel, IEnumerable<TItem>>> selectedValuesExpr, Position position)
    {
        var valueOf = valueExpr.Compile();
        var selectedValues = selectedValuesExpr?.Compile();
        return Render(htmlHelper, listNameExpr, sourceDataExpr, valueOf, textToDisplayExpr, position, model =>
        {
            var selected = selectedValues?.Invoke(model)?.Select(v => valueOf(v).ToString()).ToList() ?? new List<string>();
            return item => selected.Contains(valueOf(item).ToString());
        });
    }

    public static IHtmlContent CheckBoxListFor<TModel, TProperty, TItem, TValue, TKey>(this IHtmlHelper<TModel> htmlHelper,
        Expression<Func<TModel, TProperty>> listNameExpr, Expression<Func<TModel, IEnumerable<TItem>>> sourceDataExpr,
        Expression<Func<TItem, TValue>> valueExpr, Expression<Func<TItem, TKey>> textToDisplayExpr,
        Expression<Func<TItem, bool>> selectedValueExpr, Position position)
    {
        var isSelected = selectedValueExpr?.Compile();
        return Render(htmlHelper, listNameExpr, sourceDataExpr, valueExpr.Compile(), textToDisplayExpr, position,
            _ => item => isSelected != null && isSelected(item));
    }

    private static IHtmlContent Render<TModel, TProperty, TItem, TValue, TKey>(IHtmlHelper<TModel> htmlHelper,
        Expression<Func<TModel, TProperty>> listNameExpr, Expression<Func<TModel, IEnumerable<TItem>>> sourceDataExpr,
        Func<TItem, TValue> valueOf, Expression<Func<TItem, TKey>> textToDisplayExpr, Position position,
        Func<TModel, Func<TItem, bool>> selection)
    {
        if (sourceDataExpr == null || sourceDataExpr.Body.ToString() == "null")
        {
            return new HtmlString("No Records...");
        }

        var model = htmlHelper.ViewData.Model;
        if (model == null)
        {
            throw new NoNullAllowedException("View Model cannot be null! Please make sure your View Model is created and passed to this View");
        }

        var name = htmlHelper.NameFor(listNameExpr);
        if (string.IsNullOrEmpty(name))
        {
            throw new ArgumentException("Name of the CheckBoxList cannot be null or empty", nameof(listNameExpr));
        }

        var items = sourceDataExpr.Compile()(model).ToList();
        var textOf = textToDisplayExpr.Compile();
        var isSelected = selection(model);
        if (items.Count == 0)
        {
            return new HtmlString("No Records...");
        }

        var rightToLeft = position is Position.Horizontal_RightToLeft or Position.Vertical_RightToLeft;
        var separator = position is Position.Vertical or Position.Vertical_RightToLeft ? "<br/>" : " &nbsp; ";
        var id = TagBuilder.CreateSanitizedId(name, "_");
        var invalid = htmlHelper.ViewData.ModelState.TryGetValue(name, out var state) && state.Errors.Count > 0;
        var requestItems = htmlHelper.ViewContext.HttpContext.Items;
        using var writer = new StringWriter();
        if (rightToLeft)
        {
            writer.Write("<div style=\"text-align: right;\">");
        }

        foreach (var item in items)
        {
            var counter = requestItems.TryGetValue(CounterKey, out var last) ? (int)last + 1 : 0;
            requestItems[CounterKey] = counter;
            var itemId = id + counter;
            var input = new TagBuilder("input") { TagRenderMode = TagRenderMode.SelfClosing };
            if (isSelected(item))
            {
                input.MergeAttribute("checked", "checked");
            }

            input.MergeAttribute("type", "checkbox");
            input.MergeAttribute("value", valueOf(item).ToString());
            input.MergeAttribute("name", name);
            input.MergeAttribute("id", itemId);
            if (invalid)
            {
                input.AddCssClass(HtmlHelper.ValidationInputCssClassName);
            }

            var label = new TagBuilder("label");
            label.MergeAttribute("for", itemId);
            label.InnerHtml.Append(textOf(item).ToString());
            if (rightToLeft)
            {
                label.WriteTo(writer, HtmlEncoder.Default);
                input.WriteTo(writer, HtmlEncoder.Default);
            }
            else
            {
                input.WriteTo(writer, HtmlEncoder.Default);
                label.WriteTo(writer, HtmlEncoder.Default);
            }

            writer.Write(separator);
        }

        if (rightToLeft)
        {
            writer.Write("</div>");
        }

        return new HtmlString(writer.ToString());
    }
}
