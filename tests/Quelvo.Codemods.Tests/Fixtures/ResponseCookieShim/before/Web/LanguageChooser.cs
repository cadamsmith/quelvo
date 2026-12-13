using Microsoft.AspNetCore.Http;

namespace Tideworks.Web
{
    public class LanguageChooser
    {
        public void Choose(HttpContext context, string language)
        {
            var cookie = context.Response.Cookies["lang"];
            cookie.Value = language;
            cookie.HttpOnly = true;
        }

        public string Current(HttpContext context) => context.Request.Cookies["lang"];
    }
}
