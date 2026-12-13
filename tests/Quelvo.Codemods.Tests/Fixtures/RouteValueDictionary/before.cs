using System.Collections.Generic;
using System.Web.Routing;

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

        public static System.Web.Routing.RouteValueDictionary Empty() => new System.Web.Routing.RouteValueDictionary();
    }
}
