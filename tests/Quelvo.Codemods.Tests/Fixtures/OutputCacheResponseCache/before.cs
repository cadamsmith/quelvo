using System.Web.Mvc;
using System.Web.UI;

namespace Harbour.Portal.Web.Controllers
{
    public class TideController : Controller
    {
        [OutputCache(Duration = 14400)] //4 hours
        public ActionResult Today() => View();

        [OutputCache(
            Duration = TideSettings.ChartSeconds,
            Location = OutputCacheLocation.Downstream,
            VaryByParam = "size")]
        public ActionResult Chart(int size) => View();

        [OutputCache(Duration = 60, Location = OutputCacheLocation.Client)]
        public ActionResult Mine() => View();

        [OutputCache(Location = OutputCacheLocation.None, NoStore = true)]
        public ActionResult Check() => Json(true);

        [OutputCache(VaryByHeader = "Accept-Language", Duration = 3600, Location = OutputCacheLocation.Server)]
        public ActionResult Names() => View();

        [OutputCache(Order = 2, VaryByParam = "none", Location = OutputCacheLocation.Server, Duration = 600)]
        public ActionResult Shell() => View();

        // A profile from Web.config: left.
        [OutputCache(CacheProfile = "Tides")]
        public ActionResult Profiled() => View();
    }
}
