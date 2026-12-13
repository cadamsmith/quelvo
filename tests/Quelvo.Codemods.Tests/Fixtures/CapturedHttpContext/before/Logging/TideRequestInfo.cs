using System;
using System.Web;

namespace Harbor.Berths.Logging
{
    /// <summary>Read by the log layout when a line is written.</summary>
    public class TideRequestInfo
    {
        public override string ToString()
        {
            if (HttpContext.Current == null)
            {
                return "no request";
            }

            return HttpContext.Current?.Request?.RawUrl + " from " + HttpContext.Current.Request.UserAgent;
        }

        public Uri Address => HttpContext.Current.Request.Url;
    }
}
