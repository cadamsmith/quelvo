using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Http;

namespace LegacyPortal.Web.Api
{
    // Synthetic fixture: Web API 2 actions that return a bare string.
    public class LookupController : ApiController
    {
        // Flagged: Web API 2 content-negotiates this; ASP.NET Core writes text/plain.
        public string Get()
        {
            return "{\"status\":\"ok\"}";
        }

        // Flagged: same problem behind a Task.
        public Task<string> GetAsync(int id)
        {
            return Task.FromResult(id.ToString());
        }

        // Not flagged: returns an object.
        public IEnumerable<int> GetIds()
        {
            return new[] { 1, 2, 3 };
        }

        // Not flagged: not an action.
        private string Format(int id)
        {
            return id.ToString();
        }
    }
}
