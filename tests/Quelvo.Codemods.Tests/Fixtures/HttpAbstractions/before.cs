using System;
using System.Web;

namespace Fenwick.Web.Services
{
    public class VisitorContext
    {
        private readonly HttpContextBase _context;

        public VisitorContext()
            : this(new HttpContextWrapper(HttpContext.Current))
        {
        }

        public VisitorContext(HttpContextBase context)
        {
            _context = context;
        }

        public HttpRequestBase Request => _context.Request;

        public HttpSessionStateBase Session => _context.Session;

        public static string Agent(System.Web.HttpRequestBase request) => request.UserAgent;

        public void Write(HttpResponseBase response, string text)
        {
            response.Write(text);
        }
    }
}
