using System;
using System.Web.Routing;
using Microsoft.AspNetCore.Routing;

namespace Orchard.Core
{
    public class PlotRoutes
    {
        public static void Register(RouteCollection routes, RequestContext context)
        {
            var data = context.RouteData;
            routes.Add("plot", new Route("plots/{id}", new RouteValueDictionary(new { id = 1 }), null));
            Console.WriteLine(data.Values["id"]);
        }

        public static Microsoft.AspNetCore.Routing.RouteData Current() => RouteTable.Routes.GetRouteData(null);
    }
}
