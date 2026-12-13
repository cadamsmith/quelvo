using System;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Quay.Web.Filters
{
    public class OwnsBedAttribute : Attribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            var url = filterContext.HttpContext.RequestServices.GetRequiredService<IUrlHelperFactory>().GetUrlHelper(filterContext);
            filterContext.Result = new RedirectResult(url.Action("Index", "Beds"));
        }
    }

    public static class Links
    {
        public static string Bed(HttpContext httpContext, int id) => httpContext.RequestServices.GetRequiredService<IUrlHelperFactory>().GetUrlHelper(new ActionContext(httpContext, httpContext.GetRouteData(), new ActionDescriptor())).Action("Detail", "Beds", new { id });
    }
}
