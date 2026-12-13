using System.Web;
using Microsoft.AspNetCore.Mvc;
using Harbour.Portal.Web.Security;

namespace Harbour.Portal.Web.Filters
{
    /// <summary>Lets a berth clerk in; anyone else signed in sees the refusal page.</summary>
    public abstract class ClerkAttribute : AuthorizeAttribute
    {
        protected abstract bool Allowed();

        protected override bool AuthorizeCore(HttpContextBase httpContext)
        {
            return base.AuthorizeCore(httpContext) && Allowed();
        }

        protected override void HandleUnauthorizedRequest(AuthorizationContext filterContext)
        {
            if (!filterContext.HttpContext.User.Identity.IsAuthenticated)
            {
                base.HandleUnauthorizedRequest(filterContext);
                return;
            }

            AuditTrail.Add(filterContext.ActionDescriptor.ControllerDescriptor.ControllerName, filterContext.ActionDescriptor.ActionName);
            if (filterContext.HttpContext.Request.IsAjaxRequest())
            {
                filterContext.HttpContext.Response.StatusCode = 403;
                filterContext.Result = new JsonResult { Data = new { Ok = false }, JsonRequestBehavior = JsonRequestBehavior.AllowGet };
            }
            else
            {
                filterContext.Result = new ViewResult { ViewName = "Refused" };
            }
        }
    }

    public class BerthClerkAttribute : ClerkAttribute
    {
        protected override bool Allowed()
        {
            return Desk.IsBerthClerk;
        }
    }

    /// <summary>Night shift only; a refused request is challenged.</summary>
    public sealed class NightShiftAttribute : AuthorizeAttribute
    {
        protected override bool AuthorizeCore(HttpContextBase httpContext)
        {
            if (!base.AuthorizeCore(httpContext))
            {
                return false;
            }

            return Desk.OnNightShift;
        }
    }
}
