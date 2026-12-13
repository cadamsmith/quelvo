using System.IO;
using System.Web.Mvc;

namespace Quay.Portal
{
    public class GateController : Controller
    {
        public bool Open() => (Request.HttpContext.User.Identity?.IsAuthenticated == true) && (this.Request.HttpContext.Connection.RemoteIpAddress is not null && (System.Net.IPAddress.IsLoopback(this.Request.HttpContext.Connection.RemoteIpAddress) || this.Request.HttpContext.Connection.RemoteIpAddress.Equals(this.Request.HttpContext.Connection.LocalIpAddress)));

        public Stream Upload() => Request.Body;

        public bool Partial() => Request.Headers["X-Requested-With"] == "XMLHttpRequest";

        public string Root() => (HttpContext.Request.PathBase.HasValue ? HttpContext.Request.PathBase.Value : "/");
    }
}
