using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Web;
using System.Web.Mvc;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Orchard.Web.Helpers
{
    public static class PlotHtmlHelpers
    {
        public static IHtmlContent Version(this IHtmlHelper helper)
        {
            return new HtmlString("1.2");
        }

        public static HtmlString VacancyBadge<TModel>(this IHtmlHelper<TModel> html, Expression<Func<TModel, bool>> vacant)
        {
            return vacant == null ? HtmlString.Empty : new HtmlString("<span class=\"badge\">vacant</span>");
        }

        // MvcHtmlString.Create is MVC 5's way to skip encoding.
        public static string Plain(IHtmlHelper helper) => "HtmlHelper";
    }

    public class PlotPanel<TModel>
    {
        public PlotPanel(IHtmlHelper<TModel> html, object attributes)
        {
            Html = html;
            Attributes = HtmlHelper.AnonymousObjectToHtmlAttributes(attributes);
        }

        public IHtmlHelper<TModel> Html { get; }

        public IDictionary<string, object> Attributes { get; }
    }
}
