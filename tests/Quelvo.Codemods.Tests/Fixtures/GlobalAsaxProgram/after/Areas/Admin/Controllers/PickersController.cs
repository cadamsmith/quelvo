using Microsoft.AspNetCore.Mvc;

namespace Orchard.Web.Areas.Admin.Controllers
{
    // Who picks which rows this season.
    [Area("Admin")]
    public class PickersController : Controller
    {
        public ActionResult Index()
        {
            return View();
        }
    }
}
