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
