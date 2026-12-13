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
                ResponseCookie.For(response, cookieName).Expires = Expired;

                if (domain != null)
                {
                    ResponseCookie.For(response, cookieName).Domain = domain;
                }
            }
        }
    }
}
