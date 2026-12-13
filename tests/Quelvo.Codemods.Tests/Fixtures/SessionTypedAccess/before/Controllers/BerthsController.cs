using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;

namespace Harbor.Berths.Controllers
{
    public class BerthsController : Controller
    {
        public ActionResult Details(int berth, string name)
        {
            // Remembered so the arrivals page can offer "back to the berth".
            Session["LastBerth"] = berth;
            Session["Skipper"] = "Captain " + name;
            HttpContext.Session["Tide"] = 3;
            var manifest = new List<string> { name };
            Session["Manifest"] = manifest;
            return View();
        }

        public ActionResult Skipper()
        {
            var skipper = (string)Session["Skipper"];
            var manifest = Session["Manifest"] as List<string>;
            return Json(new { skipper, manifest, Session = Session.SessionID });
        }

        public ActionResult SignOut()
        {
            Session.Remove("Skipper");
            Session.Abandon();
            return RedirectToAction("Details");
        }
    }
}
