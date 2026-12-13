using System.Web.Mvc;

namespace Quay.Portal
{
    public class GitController : Controller
    {
        protected override void OnException(ExceptionContext filterContext)
        {
            filterContext.HttpContext.Response.Clear();
            filterContext.HttpContext.Response.StatusDescription = "Broken";
            filterContext.HttpContext.Response.TrySkipIisCustomErrors = true;
            Response.BufferOutput = false;
            Response.Charset = "";
            Response.AppendToLog("FAILURE");
            Response.AddHeader("WWW-Authenticate", "Basic realm=\"Quay\"");
        }
    }
}
