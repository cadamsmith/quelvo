using System;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;

namespace Quay.Web.Filters
{
    public class BedNameAttribute : ActionFilterAttribute
    {
        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            if (filterContext.ActionArguments.TryGetValue("bed", out var bed))
            {
                filterContext.ActionArguments["bed"] = bed?.ToString()?.Trim();
            }

            ((Controller)filterContext.Controller).ViewBag.Season = Season(((Controller)filterContext.Controller).ControllerContext);
        }

        private static string Season(ControllerContext context) => context.RouteData.Values["season"] as string ?? "spring";
    }

    public class OwnsBedAttribute : Attribute, IAuthorizationFilter
    {
        public void OnAuthorization(AuthorizationFilterContext filterContext)
        {
            var bed = filterContext.RouteData.Values["id"];
            if (bed == null)
            {
                filterContext.HttpContext.RequestServices.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(filterContext.HttpContext)["BedNotFound"] = true;
                filterContext.HttpContext.RequestServices.GetRequiredService<ITempDataDictionaryFactory>().GetTempData(filterContext.HttpContext).Save();
                filterContext.Result = new RedirectResult("/beds");
            }
        }
    }
}
