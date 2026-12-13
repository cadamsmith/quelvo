using System.Web.Mvc;

namespace Harbour.Portal.Web.Filters
{
    /// <summary>The user must hold the given access to the berth in the route.</summary>
    public class AuthorizeBerthAccessAttribute : AuthorizeAttribute
    {
        private readonly BerthAccess _access;

        public AuthorizeBerthAccessAttribute(BerthAccess access)
        {
            _access = access;
        }

        public override void OnAuthorization(AuthorizationContext filterContext)
        {
            var berthId = int.Parse((string)filterContext.RouteData.Values["id"]);

            if (!BerthSecurity.Allows(filterContext.HttpContext.User.Identity.Name, berthId, _access))
            {
                filterContext.Result = new HttpUnauthorizedResult("You may not open this berth");
            }

            base.OnAuthorization(filterContext);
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
