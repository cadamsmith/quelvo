using System.Collections.Generic;
using System.Web.Http;

namespace LegacyPortal.Web.Api
{
    // Synthetic fixture: derives from ApiController but lacks the "Controller" suffix,
    // so Web API 2 never routes to it and ASP.NET Core would.
    public class LookupArchive : ApiController
    {
        public IEnumerable<int> GetArchivedIds()
        {
            return new[] { 4, 5 };
        }
    }
}
