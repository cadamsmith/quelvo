using Garden.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting;
using System.IO;

namespace Garden.Web.Controllers
{
    public class LabelsController : Controller
    {
        private readonly IWebHostEnvironment _environment;

        public LabelsController(IWebHostEnvironment environment)
        {
            _environment = environment;
        }

        public ActionResult Print(string plant)
        {
            var path = LabelFiles.Write(_environment, plant, plant.ToUpperInvariant());
            return Content(path);
        }
    }
}
