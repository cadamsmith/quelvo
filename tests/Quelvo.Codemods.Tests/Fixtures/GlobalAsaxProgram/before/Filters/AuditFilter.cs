using Microsoft.AspNetCore.Mvc.Filters;

namespace Orchard.Web.Filters
{
    public class AuditFilter : ActionFilterAttribute
    {
        public AuditFilter(string source)
        {
            Source = source;
        }

        public string Source { get; }
    }
}
