using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Web;
using System.Web.Mvc;

namespace Orchard.Web.Helpers
{
    public static class PlotHtmlHelpers
    {
        public static IHtmlString Version(this HtmlHelper helper)
        {
            return MvcHtmlString.Create("1.2");
        }

        public static MvcHtmlString VacancyBadge<TModel>(this HtmlHelper<TModel> html, Expression<Func<TModel, bool>> vacant)
        {
            return vacant == null ? MvcHtmlString.Empty : MvcHtmlString.Create("<span class=\"badge\">vacant</span>");
        }

        // MvcHtmlString.Create is MVC 5's way to skip encoding.
        public static string Plain(HtmlHelper helper) => "HtmlHelper";
    }

    public class PlotPanel<TModel>
    {
        public PlotPanel(HtmlHelper<TModel> html, object attributes)
        {
            Html = html;
            Attributes = HtmlHelper.AnonymousObjectToHtmlAttributes(attributes);
        }

        public HtmlHelper<TModel> Html { get; }

        public IDictionary<string, object> Attributes { get; }
    }
}
