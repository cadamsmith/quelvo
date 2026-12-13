using System;
using Microsoft.Extensions.DependencyInjection;
using Tidewater.Desk;

namespace Tidewater.Data
{
    public class Migration
    {
        private readonly object _desks = CurrentServices.Value.GetService(typeof(Tidewater.Desk.Data.IDeskRepository));

        // Web API's resolver, not MVC's: left.
        public object Api() => GlobalConfiguration.Configuration.DependencyResolver.GetService(typeof(object));
    }
}
