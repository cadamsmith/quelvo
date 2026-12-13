using System;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Quay.Web.Filters
{
    public class BedNameAttribute : ActionFilterAttribute
    {
        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            if (filterContext.ActionParameters.TryGetValue("bed", out var bed))
            {
                filterContext.ActionParameters["bed"] = bed?.ToString()?.Trim();
            }

            filterContext.Controller.ViewBag.Season = Season(filterContext.Controller.ControllerContext);
        }

        private static string Season(ControllerContext context) => context.RouteData.Values["season"] as string ?? "spring";
    }

    public class OwnsBedAttribute : Attribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            var bed = filterContext.Controller.ControllerContext.RouteData.Values["id"];
            if (bed == null)
            {
                filterContext.Controller.TempData["BedNotFound"] = true;
                filterContext.Result = new RedirectResult("/beds");
            }
        }
    }
}
