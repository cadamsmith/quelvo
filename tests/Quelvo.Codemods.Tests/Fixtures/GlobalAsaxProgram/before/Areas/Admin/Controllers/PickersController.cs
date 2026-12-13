using Microsoft.AspNetCore.Mvc;

namespace Orchard.Web.Areas.Admin.Controllers
{
    // Who picks which rows this season.
    public class PickersController : Controller
    {
        public ActionResult Index()
        {
            return View();
        }
    }
}
