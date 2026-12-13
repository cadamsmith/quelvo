using System;
using System.Web;

namespace Quay.Portal
{
    public static class Gate
    {
        public static string Ticket(HttpRequest request) => request.QueryString["ticket"];

        public static string Home(HttpContext context)
        {
            var request = context.Request;
            var mode = request.QueryString["mode"];
            return new UriBuilder(request.Url) { Path = request.ApplicationPath }.Uri.AbsoluteUri + mode.Trim();
        }

        public static string Audit(HttpContext context)
        {
            var forwarded = context.Request.Headers["X-Forwarded-For"];
            var first = context.Request.Headers["X-Forwarded-For"].Split(',')[0];
            return context.Request.RawUrl + " " + (forwarded ?? context.Request.UserHostAddress) + first;
        }

        public static void Stamp(HttpContext context)
        {
            if (!context.Response.HeadersWritten)
            {
                context.Response.Headers["X-Quay"] = "1";
            }
        }
    }
}
