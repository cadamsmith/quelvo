using System.Web.Mvc;
using System;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Harbour.Portal.Web.Filters
{
    /// <summary>The user must hold the given access to the berth in the route.</summary>
    public class AuthorizeBerthAccessAttribute : Attribute, IAuthorizationFilter
    {
        private readonly BerthAccess _access;

        public AuthorizeBerthAccessAttribute(BerthAccess access)
        {
            _access = access;
        }

        public virtual void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            var berthId = int.Parse((string)filterContext.RouteData.Values["id"]);

            if (!BerthSecurity.Allows(filterContext.HttpContext.User.Identity.Name, berthId, _access))
            {
                filterContext.Result = new ChallengeResult();
            }

            AuthorizeAttributeOnAuthorization(filterContext);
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

    public class AuthorizeEditBerthAttribute : AuthorizeBerthAccessAttribute
    {
        public AuthorizeEditBerthAttribute()
            : base(BerthAccess.Edit)
        {
        }
    }
}
