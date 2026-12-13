using Microsoft.AspNetCore.Http;
using Harbour.Consent;

namespace Tideworks.Web
{
    public class LanguageChooser
    {
        public void Choose(HttpContext context, string language)
        {
            var cookie = ResponseCookie.For(context.Response, "lang");
            cookie.Value = language;
            cookie.HttpOnly = true;
        }

        public string Current(HttpContext context) => context.Request.Cookies["lang"];
    }
}
