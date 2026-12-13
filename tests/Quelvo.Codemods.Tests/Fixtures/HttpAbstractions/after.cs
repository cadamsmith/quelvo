using System;
using System.Web;
using Microsoft.AspNetCore.Http;

namespace Fenwick.Web.Services
{
    public class VisitorContext
    {
        private readonly HttpContext _context;

        public VisitorContext()
            : this(HttpContext.Current)
        {
        }

        public VisitorContext(HttpContext context)
        {
            _context = context;
        }

        public HttpRequest Request => _context.Request;

        public ISession Session => _context.Session;

        public static string Agent(Microsoft.AspNetCore.Http.HttpRequest request) => request.UserAgent;

        public void Write(HttpResponse response, string text)
        {
            response.Write(text);
        }
    }
}
