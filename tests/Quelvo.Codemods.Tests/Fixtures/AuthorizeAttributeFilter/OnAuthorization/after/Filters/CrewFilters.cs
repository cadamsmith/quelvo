using System;
using System.Linq;
using System.Web.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Harbour.Portal.Web.Filters
{
    public class CrewAuthorizeAttribute : Attribute, IAuthorizationFilter
    {
        public string Roles
        {
            get { return roles == null ? null : String.Join(",", roles); }
            set { roles = value == null ? null : value.Split(','); }
        }

        private string[] roles;

        public virtual void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            AuthorizeAttributeOnAuthorization(filterContext);

            if (!(filterContext.Result is ChallengeResult))
            {
                if (roles != null && !roles.Any(r => filterContext.HttpContext.User.IsInRole(r)))
                {
                    filterContext.Result = new RedirectResult("~/Home/Unauthorized");
                }
            }
        }

        /// <summary>What MVC 5's AuthorizeAttribute.OnAuthorization did (ADR 0177).</summary>
        protected void AuthorizeAttributeOnAuthorization(AuthorizationFilterContext filterContext)
        {
            if (filterContext.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            {
                return;
            }

            if (filterContext.HttpContext.User.Identity?.IsAuthenticated != true)
            {
                filterContext.Result = new ChallengeResult();
            }
        }
    }

    public sealed class CrewShiftAuthorizeAttribute : CrewAuthorizeAttribute
    {
        public override void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            base.OnAuthorization(filterContext);

            if (!(filterContext.Result is ChallengeResult) && !ShiftRota.OnShift(filterContext.HttpContext.User.Identity.Name))
            {
                filterContext.Result = new ChallengeResult();
            }
        }
    }
}
