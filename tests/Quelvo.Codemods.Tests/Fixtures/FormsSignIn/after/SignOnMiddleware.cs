using System.Threading.Tasks;
using System.Web.Security;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Quay.Portal
{
    public class SignOnMiddleware
    {
        private readonly RequestDelegate next;

        public SignOnMiddleware(RequestDelegate next)
        {
            this.next = next;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            await OnTicket(context);
            await next(context);
        }

        private static async Task OnTicket(HttpContext http)
        {
            var user = http.Request.Query["user"];
            if (user.Count == 1)
            {
                await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, user[0]) }, CookieAuthenticationDefaults.AuthenticationScheme)), new AuthenticationProperties { IsPersistent = http.Request.Query.ContainsKey("remember") });
                return;
            }

            http.Response.StatusCode = 401;
        }
    }
}
