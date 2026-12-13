using System;
using System.Web;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Http;

namespace Quay.Portal
{
    public static class Gate
    {
        public static string Ticket(HttpRequest request) => request.Query["ticket"];

        public static string Home(HttpContext context)
        {
            var request = context.Request;
            var mode = (string)request.Query["mode"];
            return new UriBuilder(new Uri(request.GetEncodedUrl())) { Path = (request.PathBase.HasValue ? request.PathBase.Value : "/") }.Uri.AbsoluteUri + mode.Trim();
        }

        public static string Audit(HttpContext context)
        {
            var forwarded = (string)context.Request.Headers["X-Forwarded-For"];
            var first = ((string)context.Request.Headers["X-Forwarded-For"]).Split(',')[0];
            return context.Request.GetEncodedPathAndQuery() + " " + (forwarded ?? context.Request.HttpContext.Connection.RemoteIpAddress?.ToString()) + first;
        }

        public static void Stamp(HttpContext context)
        {
            if (!context.Response.HasStarted)
            {
                context.Response.Headers["X-Quay"] = "1";
            }
        }
    }
}
