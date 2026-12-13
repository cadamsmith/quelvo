using Autofac;
using Orchard.Web.Services;

namespace Orchard.Web.Modules
{
    public class OrchardModule : Module
    {
        private readonly string season;

        public OrchardModule(string season)
        {
            this.season = season;
        }

        protected override void Load(ContainerBuilder builder)
        {
            builder.RegisterInstance(new Season(season));
            builder.RegisterType<TreeCatalog>().As<ITreeCatalog>().InstancePerRequest();
        }
    }
}
