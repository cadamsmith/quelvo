using System;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Harbor.Berths.Data;

namespace Harbor.Berths.Controllers
{
    public class DockController : Controller
    {
        private readonly HarborContext db = new HarborContext();
        private readonly TideTable tides = new TideTable();

        public ActionResult Index()
        {
            return View(db.Berths.ToList());
        }

        /// <summary>The tide banner on every page.</summary>
        [ChildActionOnly]
        public PartialViewResult TideBanner()
        {
            ViewBag.HighWater = tides.Next(DateTime.Now);
            ViewBag.Moored = db.Berths.Count(b => b.VesselName != null);
            return PartialView("_TideBanner");
        }

        [ChildActionOnly]
        public ActionResult QueueCount()
        {
            ViewBag.Waiting = db.Arrivals.Count(a => a.BerthId == null);
            return PartialView();
        }

        [ChildActionOnly]
        [OutputCache(Duration = 60)]
        public PartialViewResult Weather()
        {
            return PartialView("_Weather");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                db.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
