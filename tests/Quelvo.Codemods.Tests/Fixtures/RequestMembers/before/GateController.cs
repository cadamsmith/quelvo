using System.IO;
using System.Web.Mvc;

namespace Quay.Portal
{
    public class GateController : Controller
    {
        public bool Open() => Request.IsAuthenticated && this.Request.IsLocal;

        public Stream Upload() => Request.GetBufferlessInputStream(disableMaxRequestLength: true);

        public bool Partial() => Request.IsAjaxRequest();

        public string Root() => HttpContext.Request.ApplicationPath;
    }
}
