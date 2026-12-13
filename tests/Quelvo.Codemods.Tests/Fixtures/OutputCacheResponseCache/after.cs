using System.Web.Mvc;
using Microsoft.AspNetCore.Mvc;

namespace Harbour.Portal.Web.Controllers
{
    public class TideController : Controller
    {
        [ResponseCache(Duration = 14400)] //4 hours
        public ActionResult Today() => View();

        [ResponseCache(Duration = TideSettings.ChartSeconds)]
        public ActionResult Chart(int size) => View();

        [ResponseCache(Duration = 60, Location = ResponseCacheLocation.Client)]
        public ActionResult Mine() => View();

        [ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
        public ActionResult Check() => Json(true);

        [ResponseCache(Location = ResponseCacheLocation.None, VaryByHeader = "Accept-Language")]
        public ActionResult Names() => View();

        [ResponseCache(Location = ResponseCacheLocation.None, Order = 2)]
        public ActionResult Shell() => View();

        // A profile from Web.config: left.
        [OutputCache(CacheProfile = "Tides")]
        public ActionResult Profiled() => View();
    }
}
