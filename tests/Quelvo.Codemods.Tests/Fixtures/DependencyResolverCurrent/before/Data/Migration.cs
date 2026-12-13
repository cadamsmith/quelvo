using System;

namespace Tidewater.Data
{
    public class Migration
    {
        private readonly object _desks = System.Web.Mvc.DependencyResolver.Current.GetService(typeof(Tidewater.Desk.Data.IDeskRepository));

        // Web API's resolver, not MVC's: left.
        public object Api() => GlobalConfiguration.Configuration.DependencyResolver.GetService(typeof(object));
    }
}
