using System.Threading.Tasks;
using Harbor.Berths.Logging;
using log4net;
using Microsoft.AspNetCore.Http;

namespace Harbor.Berths
{
    public static class RequestEvents
    {
        // Was Application_BeginRequest.
        public static Task Application_BeginRequest(HttpContext context, RequestDelegate next)
        {
            LogicalThreadContext.Properties["request"] = new TideRequestInfo(context);
            LogicalThreadContext.Properties["note"] = new BerthNote();
            return next(context);
        }
    }
}
