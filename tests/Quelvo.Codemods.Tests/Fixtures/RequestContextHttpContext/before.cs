using System.Web;
using System.Web.Mvc;
using System.Web.Routing;

namespace Lanterns.Web.Routing
{
    public static class TrailExtensions
    {
        public static string TrailFor(this RequestContext requestContext, string key)
        {
            var area = requestContext.RouteData.Values["area"] as string;
            return requestContext.HttpContext.Request.Path + "/" + area + "/" + key;
        }

        public static string TrailFor(ControllerContext controllerContext, string key) =>
            controllerContext.RequestContext.TrailFor(key);

        public static string Lamp(this HttpContextBase httpContext) => httpContext.Request.Path;

        // An overload that already takes the context: retyped, this one would call itself.
        public static string Lamp(this RequestContext requestContext) => requestContext.HttpContext.Lamp();
    }

    public class LanternFilter : ActionFilterAttribute
    {
        private readonly RequestContext _lit;

        public LanternFilter(RequestContext lit)
        {
            _lit = lit;
        }

        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            var user = filterContext.RequestContext.HttpContext.User;
            var action = filterContext.RequestContext.RouteData.Values["action"];
            var fromRequest = filterContext.HttpContext.Request.RequestContext.RouteData.Values["controller"];
            var routed = filterContext.RequestContext;
            var lit = this._lit.HttpContext.Items["lit"];
            Remember(routed.HttpContext, user, action, fromRequest, lit);
        }

        private void Remember(object context, params object[] values)
        {
            // Another method's context is not the field's: left alone.
        }

        public string Link(UrlHelper url, ViewContext viewContext)
        {
            var routeData = url.RequestContext.RouteData;
            return viewContext.RequestContext.HttpContext.Request.Path + routeData.Values.Count;
        }

        public RequestContext Fake() => new RequestContext(null, new RouteData());

        public object Kind() => typeof(RequestContext);
    }
}
