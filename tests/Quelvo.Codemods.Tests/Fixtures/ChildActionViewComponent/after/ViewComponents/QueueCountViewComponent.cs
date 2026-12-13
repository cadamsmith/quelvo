using System;
using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Harbor.Berths.Data;

namespace Harbor.Berths.Controllers
{
    public class QueueCountViewComponent : ViewComponent
    {
        public IViewComponentResult Invoke()
        {
            using var db = new HarborContext();
            ViewBag.Waiting = db.Arrivals.Count(a => a.BerthId == null);
            return View("~/Views/Dock/QueueCount.cshtml");
        }
    }
}
