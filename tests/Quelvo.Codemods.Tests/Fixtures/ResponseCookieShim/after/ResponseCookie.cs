#nullable disable

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Harbour.Consent
{
    /// <summary>
    /// Was System.Web's Response.Cookies[name] (ADR 0212): the response's cookie of that name, added empty if it is
    /// not there yet. Every cookie is appended when the response starts, as System.Web sent them with the headers.
    /// An Expires in the past deletes the cookie in the browser.
    /// </summary>
    internal sealed class ResponseCookie
    {
        private const string ItemsKey = "Harbour.Consent.ResponseCookie";

        private ResponseCookie(string name)
        {
            Name = name;
        }

        public string Name { get; }

        public string Value { get; set; } = "";

        /// <summary>DateTime.MinValue, the default, makes a session cookie, as in System.Web.</summary>
        public DateTime Expires { get; set; }

        public string Domain { get; set; }

        public string Path { get; set; } = "/";

        public bool Secure { get; set; }

        public bool HttpOnly { get; set; }

        public static ResponseCookie For(HttpResponse response, string name)
        {
            if (response == null)
            {
                throw new ArgumentNullException(nameof(response));
            }

            var items = response.HttpContext.Items;
            if (!(items.TryGetValue(ItemsKey, out var held) && held is Dictionary<string, ResponseCookie> cookies))
            {
                cookies = new Dictionary<string, ResponseCookie>(StringComparer.OrdinalIgnoreCase);
                items[ItemsKey] = cookies;
                response.OnStarting(() =>
                {
                    foreach (var cookie in cookies.Values)
                    {
                        response.Cookies.Append(cookie.Name, cookie.Value ?? "", new CookieOptions
                        {
                            Expires = cookie.Expires == DateTime.MinValue ? null : new DateTimeOffset(cookie.Expires),
                            Domain = cookie.Domain,
                            Path = cookie.Path,
                            Secure = cookie.Secure,
                            HttpOnly = cookie.HttpOnly,
                        });
                    }

                    return Task.CompletedTask;
                });
            }

            if (!cookies.TryGetValue(name, out var found))
            {
                found = new ResponseCookie(name);
                cookies[name] = found;
            }

            return found;
        }
    }
}
