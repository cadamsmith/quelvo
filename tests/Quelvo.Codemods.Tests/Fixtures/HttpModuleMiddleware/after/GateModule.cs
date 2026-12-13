using System;
using System.Web;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Quay.Portal
{
    /// <summary>Closes the portal outside opening hours and stamps every response.</summary>
    public class GateModule
    {
        private static readonly object Completed = new object();

        private readonly RequestDelegate next;

        public GateModule(RequestDelegate next)
        {
            this.next = next;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            context.Response.OnStarting(() =>
            {
                OnHeaders(context);
                return Task.CompletedTask;
            });

            try
            {
                OnBegin(context);
                if (context.Items.ContainsKey(Completed))
                {
                    return;
                }

                await next(context);
            }
            catch (Exception exception)
            {
                OnError(context, exception);
                throw;
            }
        }

        /// <summary>Was HttpApplication.CompleteRequest(): the rest of this request's events, and the app, are skipped.</summary>
        private static void CompleteRequest(HttpContext context)
        {
            context.Items[Completed] = true;
        }

        private void OnBegin(HttpContext http)
        {
            if (Hours.Closed)
            {
                http.Response.StatusCode = 503;
                CompleteRequest(http);
            }
        }

        private void OnHeaders(HttpContext http)
        {
            http.Response.Headers["X-Quay"] = "1";
        }

        private static void OnError(HttpContext http, Exception exception)
        {
            Hours.Log(exception);
        }
    }
}
