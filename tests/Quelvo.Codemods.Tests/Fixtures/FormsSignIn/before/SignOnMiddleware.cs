using System.Threading.Tasks;
using System.Web.Security;
using Microsoft.AspNetCore.Http;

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
            OnTicket(context);
            await next(context);
        }

        private static void OnTicket(HttpContext http)
        {
            var user = http.Request.Query["user"];
            if (user.Count == 1)
            {
                FormsAuthentication.SetAuthCookie(user[0], http.Request.Query.ContainsKey("remember"));
                return;
            }

            http.Response.StatusCode = 401;
            http.Response.SuppressFormsAuthenticationRedirect = true;
        }
    }
}
