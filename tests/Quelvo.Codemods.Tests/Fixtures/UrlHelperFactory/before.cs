using System;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Quay.Web.Filters
{
    public class OwnsBedAttribute : Attribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            var url = new UrlHelper(filterContext.HttpContext);
            filterContext.Result = new RedirectResult(url.Action("Index", "Beds"));
        }
    }

    public static class Links
    {
        public static string Bed(HttpContext httpContext, int id) => new UrlHelper(httpContext).Action("Detail", "Beds", new { id });
    }
}
