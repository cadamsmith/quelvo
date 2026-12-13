using System.Web.Routing;
using Ledgerline.Web.Settings;

namespace Ledgerline.Web.Areas.Backoffice
{
    public class BackofficeRegistration
    {
        public void Register(RouteCollection routes, LedgerSettings settings)
        {
            if (settings.DataAdminEnabled)
            {
                // Quelvo: not migrated, ASP.NET Dynamic Data (ADR 0224): ScaffoldSetup.Register( routes, "Backoffice/Data");
            }

            routes.MapRoute("Backoffice_default", "Backoffice/{controller}/{action}");
        }
    }
}
