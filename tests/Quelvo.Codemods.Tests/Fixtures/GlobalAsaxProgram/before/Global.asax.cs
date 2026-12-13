using System;
using System.Configuration;
using System.Reflection;
using System.Threading;
using System.Web;
using System.Web.Http;
using System.Web.Mvc;
using System.Web.Optimization;
using System.Web.Routing;
using Autofac;
using Autofac.Integration.Mvc;
using Autofac.Integration.WebApi;
using Orchard.Web.Modules;
using Orchard.Web.Services;

namespace Orchard.Web
{
    public class MvcApplication : HttpApplication
    {
        private IContainer container;

        protected void Application_Start()
        {
            AreaRegistration.RegisterAllAreas();
            GlobalConfiguration.Configure(WebApiConfig.Register);
            FilterConfig.RegisterGlobalFilters(GlobalFilters.Filters);
            RouteConfig.RegisterRoutes(RouteTable.Routes);
            BundleConfig.RegisterBundles(BundleTable.Bundles);
            container = BuildContainer();
            WarmUpHarvest();
        }

        protected void Session_Start(object sender, EventArgs e)
        {
            Session["VisitStarted"] = DateTime.UtcNow;
            Session["Picker"] = User.Identity.Name;
        }

        // Every page, image and script counts as a visit to the orchard.
        protected void Application_BeginRequest()
        {
            Interlocked.Increment(ref Visits);
        }

        public static long Visits;

        /// <summary>
        /// Registers the orchard services (Autofac docs: integration/mvc).
        /// </summary>
        private IContainer BuildContainer()
        {
            var builder = new ContainerBuilder();
            var assembly = Assembly.GetExecutingAssembly();
            builder.RegisterControllers(assembly).InstancePerRequest();
            builder.RegisterApiControllers(assembly);

            var season = ConfigurationManager.AppSettings["HarvestSeason"];
            builder.RegisterModule(new OrchardModule(season));
            builder.RegisterType<HarvestLog>().As<IHarvestLog>().SingleInstance();

            var built = builder.Build();
            DependencyResolver.SetResolver(new AutofacDependencyResolver(built));
            GlobalConfiguration.Configuration.DependencyResolver = new AutofacWebApiDependencyResolver(built);
            return built;
        }

        private void WarmUpHarvest()
        {
            // Fills the harvest cache before the first visitor.
            container.Resolve<IHarvestLog>().Load(ConfigurationManager.ConnectionStrings["Orchard"].ConnectionString);
        }
    }
}
