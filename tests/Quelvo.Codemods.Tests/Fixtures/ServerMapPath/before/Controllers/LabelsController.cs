using Garden.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace Garden.Web.Controllers
{
    public class LabelsController : Controller
    {
        public ActionResult Print(string plant)
        {
            var path = LabelFiles.Write(plant, plant.ToUpperInvariant());
            return Content(path);
        }
    }
}
