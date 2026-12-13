using System.Web.Mvc;
using Orchard.Web.Filters;

namespace Orchard.Web
{
    public class FilterConfig
    {
        public static void RegisterGlobalFilters(GlobalFilterCollection filters)
        {
            filters.Add(new HandleErrorAttribute());
            filters.Add(new AuthorizeAttribute());
            filters.Add(new AuditFilter("orchard"));
        }
    }
}
