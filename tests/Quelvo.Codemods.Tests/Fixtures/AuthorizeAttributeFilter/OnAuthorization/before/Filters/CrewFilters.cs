using System;
using System.Linq;
using System.Web.Mvc;

namespace Harbour.Portal.Web.Filters
{
    public class CrewAuthorizeAttribute : AuthorizeAttribute
    {
        public new string Roles
        {
            get { return roles == null ? null : String.Join(",", roles); }
            set { roles = value == null ? null : value.Split(','); }
        }

        private string[] roles;

        public override void OnAuthorization(AuthorizationContext filterContext)
        {
            base.OnAuthorization(filterContext);

            if (!(filterContext.Result is HttpUnauthorizedResult))
            {
                if (roles != null && !roles.Any(r => filterContext.HttpContext.User.IsInRole(r)))
                {
                    filterContext.Result = new RedirectResult("~/Home/Unauthorized");
                }
            }
        }
    }

    public sealed class CrewShiftAuthorizeAttribute : CrewAuthorizeAttribute
    {
        public override void OnAuthorization(AuthorizationContext filterContext)
        {
            base.OnAuthorization(filterContext);

            if (!(filterContext.Result is HttpUnauthorizedResult) && !ShiftRota.OnShift(filterContext.HttpContext.User.Identity.Name))
            {
                filterContext.Result = new HttpUnauthorizedResult();
            }
        }
    }
}
