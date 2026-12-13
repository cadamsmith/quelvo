using System;
using Microsoft.AspNetCore.Http;

namespace Harbour.Consent.Consent
{
    public class TrackingCookies
    {
        private static readonly DateTime Expired = new DateTime(2001, 1, 1);

        public void Forget(HttpContext httpContext, string cookieName, string domain)
        {
            var request = httpContext.Request;
            var response = httpContext.Response;
            if (request.Cookies[cookieName] != null)
            {
                response.Cookies[cookieName].Expires = Expired;

                if (domain != null)
                {
                    response.Cookies[cookieName].Domain = domain;
                }
            }
        }
    }
}
