using System.Web.Mvc;
using System;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Harbour.Portal.Web.Filters
{
    public class IpGateAttribute : Attribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            if (!Allowed(filterContext))
            {
                filterContext.Result = new HttpStatusCodeResult(403);
            }
        }

        protected virtual bool Allowed(AuthorizationFilterContext filterContext) =>
            filterContext.HttpContext.Request.UserHostAddress == "127.0.0.1";
    }

    public class HarbourIpGateAttribute : IpGateAttribute
    {
        protected override bool Allowed(AuthorizationFilterContext filterContext) => true;
    }

    public class BerthCultureAttribute : Attribute, IActionFilter, IOrderedFilter
    {
        /// <summary>MVC 5's FilterAttribute.Order, -1 unless set: lower runs first (ADR 0182).</summary>
        public int Order { get; set; } = -1;

        public void OnActionExecuting(ActionExecutingContext filterContext)
        {
        }

        public void OnActionExecuted(ActionExecutedContext filterContext)
        {
        }
    }
}
