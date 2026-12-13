using System;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Harbor.Berths.Data;

namespace Harbor.Berths.Controllers
{
    public class TideBannerViewComponent : ViewComponent
    {
        /// <summary>The tide banner on every page.</summary>
        public IViewComponentResult Invoke()
        {
            using var db = new HarborContext();
            var tides = new TideTable();
            ViewBag.HighWater = tides.Next(DateTime.Now);
            ViewBag.Moored = db.Berths.Count(b => b.VesselName != null);
            return View("~/Views/Shared/_TideBanner.cshtml");
        }
    }
}
