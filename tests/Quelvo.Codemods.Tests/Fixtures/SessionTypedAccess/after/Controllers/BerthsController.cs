using System.Collections.Generic;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using System.Text.Json;

namespace Harbor.Berths.Controllers
{
    public class BerthsController : Controller
    {
        public ActionResult Details(int berth, string name)
        {
            // Remembered so the arrivals page can offer "back to the berth".
            HttpContext.Session.SetInt32("LastBerth", berth);
            HttpContext.Session.SetString("Skipper", "Captain " + name);
            HttpContext.Session.SetInt32("Tide", 3);
            var manifest = new List<string> { name };
            HttpContext.Session.SetString("Manifest", JsonSerializer.Serialize(manifest));
            return View();
        }

        public ActionResult Skipper()
        {
            var skipper = (string)HttpContext.Session.GetString("Skipper");
            var manifest = JsonSerializer.Deserialize<List<string>>(HttpContext.Session.GetString("Manifest") ?? "null");
            return Json(new { skipper, manifest, Session = HttpContext.Session.Id });
        }

        public ActionResult SignOut()
        {
            HttpContext.Session.Remove("Skipper");
            HttpContext.Session.Clear();
            return RedirectToAction("Details");
        }
    }
}
