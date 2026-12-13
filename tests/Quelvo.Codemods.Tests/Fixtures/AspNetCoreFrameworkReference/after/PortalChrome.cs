using System.Web;

namespace Quay.Portal
{
    public static class PortalChrome
    {
        public static IHtmlString Banner(string text)
        {
            return new HtmlString("<div class=\"banner\">" + HttpUtility.HtmlEncode(text) + "</div>");
        }
    }
}
