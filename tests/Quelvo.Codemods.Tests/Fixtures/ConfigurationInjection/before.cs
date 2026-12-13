using System;
using System.Configuration;
using System.Linq;
using System.Web.Mvc;
using Garden.Web.Models;

namespace Garden.Web.Controllers
{
    public class PlantsController : Controller
    {
        private readonly IPlantStore store;

        public PlantsController(IPlantStore store)
        {
            this.store = store;
        }

        // GET: Plants?days=14
        public ActionResult Index(int? days)
        {
            var window = days ?? int.Parse(ConfigurationManager.AppSettings["Garden:WateringDays"]);
            ViewBag.Owner = System.Configuration.ConfigurationManager.AppSettings.Get("Garden:Owner");
            return View(store.Thirsty(window));
        }
    }

    public class BedsController : Controller
    {
        private readonly GardenEntities db = new GardenEntities();

        public ActionResult Export()
        {
            var connection = ConfigurationManager.ConnectionStrings["Garden"].ConnectionString;
            return Content(connection.Length.ToString());
        }

        public static string Folder()
        {
            return ConfigurationManager.AppSettings["Garden:ExportFolder"];
        }
    }

    public class SeedsController : Controller
    {
        public ActionResult Index()
        {
            ViewBag.Season = ConfigurationManager.AppSettings["Garden:Season"];
            return View();
        }
    }

    public static class GardenSettings
    {
        public static string Season
        {
            get { return ConfigurationManager.AppSettings["Garden:Season"] ?? "Spring"; }
        }
    }
}
