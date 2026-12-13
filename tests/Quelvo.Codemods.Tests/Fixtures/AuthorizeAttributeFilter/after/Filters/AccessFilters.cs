using System.Web;
using Microsoft.AspNetCore.Mvc;
using Harbour.Portal.Web.Security;
using System;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Controllers;

namespace Harbour.Portal.Web.Filters
{
    /// <summary>Lets a berth clerk in; anyone else signed in sees the refusal page.</summary>
    public abstract class ClerkAttribute : Attribute, IAuthorizationFilter
    {
        protected abstract bool Allowed();

        public void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            // As MVC 5's AuthorizeAttribute did (ADR 0125): [AllowAnonymous] skips the check; a refused request is handled.
            if (filterContext.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            {
                return;
            }

            if (!AuthorizeCore(filterContext.HttpContext))
            {
                HandleUnauthorizedRequest(filterContext);
            }
        }

        protected virtual bool AuthorizeCore(HttpContext httpContext)
        {
            return httpContext.User.Identity?.IsAuthenticated == true && Allowed();
        }

        protected virtual void HandleUnauthorizedRequest(AuthorizationFilterContext filterContext)
        {
            if (!filterContext.HttpContext.User.Identity.IsAuthenticated)
            {
                filterContext.Result = new ChallengeResult();
                return;
            }

            AuditTrail.Add(((ControllerActionDescriptor)filterContext.ActionDescriptor).ControllerName, ((ControllerActionDescriptor)filterContext.ActionDescriptor).ActionName);
            if (filterContext.HttpContext.Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                filterContext.HttpContext.Response.StatusCode = 403;
                filterContext.Result = new JsonResult(new { Ok = false });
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
    public sealed class NightShiftAttribute : Attribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            // As MVC 5's AuthorizeAttribute did (ADR 0125): [AllowAnonymous] skips the check; a refused request is handled.
            if (filterContext.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            {
                return;
            }

            if (!AuthorizeCore(filterContext.HttpContext))
            {
                filterContext.Result = new ChallengeResult();
            }
        }

        private bool AuthorizeCore(HttpContext httpContext)
        {
            if (!(httpContext.User.Identity?.IsAuthenticated == true))
            {
                return false;
            }

            return Desk.OnNightShift;
        }
    }
}
