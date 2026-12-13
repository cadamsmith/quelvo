using System.Collections.Generic;
using System.Web.Optimization;

namespace Orchard.Web
{
    public class BundleConfig
    {
        public static void RegisterBundles(BundleCollection bundles)
        {
            bundles.Add(new ScriptBundle("~/bundles/jquery").Include("~/Scripts/jquery-{version}.js"));

            bundles.Add(new ScriptBundle("~/bundles/jqueryval").Include("~/Scripts/jquery.validate*"));

            // System.Web moves Modernizr first.
            bundles.Add(new ScriptBundle("~/bundles/orchard").Include(
                "~/Scripts/orchard.js",
                "~/Scripts/modernizr-*"));

            // The map script loads jQuery itself, after it has set the page up.
            var maps = new ScriptBundle("~/bundles/maps").Include(
                "~/Scripts/map.js",
                "~/Scripts/jquery-3.7.1.js");
            maps.Orderer = new AsListedOrderer();
            bundles.Add(maps);

            bundles.Add(new StyleBundle("~/Content/css")
                .Include("~/Content/site.css", new CssRewriteUrlTransform())
                .Include("~/Content/normalize.css"));
        }

        private class AsListedOrderer : IBundleOrderer
        {
            public IEnumerable<BundleFile> OrderFiles(BundleContext context, IEnumerable<BundleFile> files)
            {
                return files;
            }
        }
    }
}
