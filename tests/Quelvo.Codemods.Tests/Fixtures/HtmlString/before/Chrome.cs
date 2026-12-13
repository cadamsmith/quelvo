using System.Web;

namespace Quay.Portal
{
    public static class Chrome
    {
        public static IHtmlString Banner(string text)
        {
            return new HtmlString("<div class=\"banner\">" + HttpUtility.HtmlEncode(text) + "</div>");
        }

        public static System.Web.IHtmlString Footer() => new System.Web.HtmlString("<footer></footer>");

        public static string Raw(IHtmlString html) => html.ToHtmlString();
    }
}
