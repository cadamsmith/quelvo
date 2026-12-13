using System.Web.Mvc;

namespace Harbour.Portal.Web.Filters
{
    public class IpGateAttribute : FilterAttribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationContext filterContext)
        {
            if (!Allowed(filterContext))
            {
                filterContext.Result = new HttpStatusCodeResult(403);
            }
        }

        protected virtual bool Allowed(AuthorizationContext filterContext) =>
            filterContext.RequestContext.HttpContext.Request.UserHostAddress == "127.0.0.1";
    }

    public class HarbourIpGateAttribute : IpGateAttribute
    {
        protected override bool Allowed(AuthorizationContext filterContext) => true;
    }

    public class BerthCultureAttribute : FilterAttribute, IActionFilter
    {
        public void OnActionExecuting(ActionExecutingContext filterContext)
        {
        }

        public void OnActionExecuted(ActionExecutedContext filterContext)
        {
        }
    }
}
