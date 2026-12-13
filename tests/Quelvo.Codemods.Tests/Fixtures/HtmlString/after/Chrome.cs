using System.Web;
using Microsoft.AspNetCore.Html;

namespace Quay.Portal
{
    public static class Chrome
    {
        public static IHtmlContent Banner(string text)
        {
            return new HtmlString("<div class=\"banner\">" + HttpUtility.HtmlEncode(text) + "</div>");
        }

        public static IHtmlContent Footer() => new HtmlString("<footer></footer>");

        public static string Raw(IHtmlContent html) => html.ToHtmlString();
    }
}
