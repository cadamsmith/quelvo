using System.Web;
using System.Web.Mvc;
using System.Web.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Lanterns.Web.Routing
{
    public static class TrailExtensions
    {
        public static string TrailFor(this HttpContext requestContext, string key)
        {
            var area = requestContext.GetRouteData().Values["area"] as string;
            return requestContext.Request.Path + "/" + area + "/" + key;
        }

        public static string TrailFor(ControllerContext controllerContext, string key) =>
            controllerContext.HttpContext.TrailFor(key);

        public static string Lamp(this HttpContextBase httpContext) => httpContext.Request.Path;

        // An overload that already takes the context: retyped, this one would call itself.
        public static string Lamp(this RequestContext requestContext) => requestContext.HttpContext.Lamp();
    }

    public class LanternFilter : ActionFilterAttribute
    {
        private readonly HttpContext _lit;

        public LanternFilter(HttpContext lit)
        {
            _lit = lit;
        }

        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            var user = filterContext.HttpContext.User;
            var action = filterContext.RouteData.Values["action"];
            var fromRequest = filterContext.HttpContext.Request.HttpContext.GetRouteData().Values["controller"];
            var routed = filterContext.HttpContext;
            var lit = this._lit.Items["lit"];
            Remember(routed, user, action, fromRequest, lit);
        }

        private void Remember(object context, params object[] values)
        {
            // Another method's context is not the field's: left alone.
        }

        public string Link(UrlHelper url, ViewContext viewContext)
        {
            var routeData = url.ActionContext.RouteData;
            return viewContext.HttpContext.Request.Path + routeData.Values.Count;
        }

        public HttpContext Fake() => new RequestContext(null, new RouteData());

        public object Kind() => typeof(RequestContext);
    }
}
