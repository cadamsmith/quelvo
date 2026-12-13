using System.Web;
using System.Web.SessionState;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Orchard.Web.Handlers
{
    public class PlotFeed
    {
        #region IHttpHandler

        /// <summary>Writes the feed.</summary>
        public async Task ProcessRequestAsync(HttpContext context)
        {
            context.Response.ContentType = "application/rss+xml";
            if (context.Request.QueryString["empty"] != null)
            {
                return;
            }

            context.Response.Write("<rss/>");
        }

        #endregion
    }
}
