using System.Web.DynamicData;
using System.Web.Routing;

namespace Ledgerline.Web.Areas.Backoffice.Scaffold
{
    public static class ScaffoldSetup
    {
        public static MetaModel Model { get; } = new MetaModel { DynamicDataFolderVirtualPath = "~/Areas/Backoffice/Scaffold" };

        public static void Register(RouteCollection routes, string root)
        {
            Model.RegisterContext(typeof(LedgerContext), new ContextConfiguration { ScaffoldAllTables = true });
            routes.Add(new DynamicDataRoute(root + "/{table}/{action}") { Model = Model });
        }
    }
}
