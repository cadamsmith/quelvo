using System.Linq;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Hosting;
using System.IO;

namespace Garden.Web.Controllers
{
    public class PhotosController : Controller
    {
        private readonly IWebHostEnvironment _environment;

        public PhotosController(IWebHostEnvironment environment)
        {
            _environment = environment;
        }

        public ActionResult Index()
        {
            var photos = Path.Combine(_environment.WebRootPath, "photos");
            return View(System.IO.Directory.GetFiles(photos).Select(System.IO.Path.GetFileName));
        }

        public ActionResult Upload()
        {
            var uploads = Path.Combine(_environment.ContentRootPath, "App_Data/uploads/");
            return Content(uploads);
        }

        public ActionResult PriceList()
        {
            return File(Path.Combine(_environment.ContentRootPath, "Templates/price-list.csv"), "text/csv");
        }

        public ActionResult Root() => Content(_environment.ContentRootPath);

        public ActionResult Export()
        {
            // Made at run time: nothing on disk says where it belongs.
            var exports = Server.MapPath("~/Exports");
            return Content(exports);
        }

        public ActionResult Named(string name) => Content(Server.MapPath("~/photos/" + name));
    }
}
