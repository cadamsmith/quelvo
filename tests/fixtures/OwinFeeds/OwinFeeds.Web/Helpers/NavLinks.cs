// Synthetic fixture: an ActionLink with a controller name as its third of four arguments, in helper code.
using System.Web.Mvc;
using System.Web.Mvc.Html;

namespace OwinFeeds.Web.Helpers
{
    public static class NavLinks
    {
        public static MvcHtmlString Orders(HtmlHelper html) =>
            html.ActionLink("Orders", "Index", "Orders", new { @class = "nav-link" });
    }
}
