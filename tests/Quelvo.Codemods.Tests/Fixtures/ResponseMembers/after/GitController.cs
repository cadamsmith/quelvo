using System.Web.Mvc;
using Microsoft.AspNetCore.Http;

namespace Quay.Portal
{
    public class GitController : Controller
    {
        protected override void OnException(ExceptionContext filterContext)
        {
            filterContext.HttpContext.Response.Clear();
            filterContext.HttpContext.Response.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseFeature>()!.ReasonPhrase = "Broken";
            Response.Headers.Append("WWW-Authenticate", "Basic realm=\"Quay\"");
        }
    }
}
