// Synthetic fixture: an OWIN startup class.
using Microsoft.Owin;
using Owin;

[assembly: OwinStartup(typeof(OwinFeeds.Web.Startup))]

namespace OwinFeeds.Web
{
    public class Startup
    {
        public void Configuration(IAppBuilder app)
        {
            app.Use((context, next) => next());
        }
    }
}
