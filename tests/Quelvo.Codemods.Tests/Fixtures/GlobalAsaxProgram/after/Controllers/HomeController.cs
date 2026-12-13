using Microsoft.AspNetCore.Mvc;

namespace Orchard.Web.Controllers
{
    [Authorize]
    public class HomeController : Controller
    {
        public IActionResult Index()
        {
            return View();
        }

        public IActionResult Trees()
        {
            return Json(new { Name = "Bramley" });
        }
    }
}
