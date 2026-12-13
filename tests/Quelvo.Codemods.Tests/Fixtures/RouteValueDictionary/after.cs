using System.Collections.Generic;
using Microsoft.AspNetCore.Routing;

namespace Orchard.Core
{
    public class PlotRoute
    {
        public PlotRoute(string action, object values)
        {
            Action = action;
            Values = new RouteValueDictionary(values);
        }

        public string Action { get; }

        public RouteValueDictionary Values { get; }

        public static Microsoft.AspNetCore.Routing.RouteValueDictionary Empty() => new Microsoft.AspNetCore.Routing.RouteValueDictionary();
    }
}
