using System.Linq;
using Microsoft.AspNetCore.Mvc;

namespace Garden.Web.Controllers
{
    public class PhotosController : Controller
    {
        public ActionResult Index()
        {
            var photos = Server.MapPath("~/photos");
            return View(System.IO.Directory.GetFiles(photos).Select(System.IO.Path.GetFileName));
        }

        public ActionResult Upload()
        {
            var uploads = Server.MapPath("~/App_Data/uploads/");
            return Content(uploads);
        }

        public ActionResult PriceList()
        {
            return File(HttpContext.Server.MapPath("~/Templates/price-list.csv"), "text/csv");
        }

        public ActionResult Root() => Content(this.Server.MapPath("~"));

        public ActionResult Export()
        {
            // Made at run time: nothing on disk says where it belongs.
            var exports = Server.MapPath("~/Exports");
            return Content(exports);
        }

        public ActionResult Named(string name) => Content(Server.MapPath("~/photos/" + name));
    }
}
