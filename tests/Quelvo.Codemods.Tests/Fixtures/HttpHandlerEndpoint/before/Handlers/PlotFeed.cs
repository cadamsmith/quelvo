using System.Web;
using System.Web.SessionState;

namespace Orchard.Web.Handlers
{
    public class PlotFeed : IHttpHandler, IReadOnlySessionState
    {
        #region IHttpHandler

        /// <summary>Not pooled.</summary>
        public bool IsReusable => false;

        /// <summary>Writes the feed.</summary>
        public void ProcessRequest(HttpContext context)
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
