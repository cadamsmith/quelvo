using System;
using System.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;

namespace Harbor.Berths.Logging
{
    /// <summary>Read by the log layout when a line is written.</summary>
    public class TideRequestInfo
    {
        private readonly HttpContext context;

        public TideRequestInfo(HttpContext context)
        {
            this.context = context;
        }

        public override string ToString()
        {
            if (context == null)
            {
                return "no request";
            }

            return context.Request.GetEncodedPathAndQuery() + " from " + (string)context.Request.Headers.UserAgent;
        }

        public Uri Address => new Uri(context.Request.GetEncodedUrl());
    }
}
