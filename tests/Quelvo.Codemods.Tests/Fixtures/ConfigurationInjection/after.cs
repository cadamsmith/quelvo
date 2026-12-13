using System;
using System.Configuration;
using Microsoft.Extensions.Configuration;
using System.Linq;
using System.Web.Mvc;
using Garden.Web.Models;

namespace Garden.Web.Controllers
{
    public class PlantsController : Controller
    {
        private readonly IPlantStore store;
        private readonly IConfiguration configuration;

        public PlantsController(IPlantStore store, IConfiguration configuration)
        {
            this.configuration = configuration;
            this.store = store;
        }

        // GET: Plants?days=14
        public ActionResult Index(int? days)
        {
            var window = days ?? int.Parse(configuration["Garden:WateringDays"]);
            ViewBag.Owner = configuration["Garden:Owner"];
            return View(store.Thirsty(window));
        }
    }

    public class BedsController : Controller
    {
        private readonly GardenEntities db = new GardenEntities();
        private readonly IConfiguration configuration;

        public BedsController(IConfiguration configuration)
        {
            this.configuration = configuration;
        }

        public ActionResult Export()
        {
            var connection = configuration.GetConnectionString("Garden");
            return Content(connection.Length.ToString());
        }

        public static string Folder()
        {
            return ConfigurationManager.AppSettings["Garden:ExportFolder"];
        }
    }

    public class SeedsController : Controller
    {
        private readonly IConfiguration _configuration;

        public SeedsController(IConfiguration configuration)
        {
            _configuration = configuration;
        }

        public ActionResult Index()
        {
            ViewBag.Season = _configuration["Garden:Season"];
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
