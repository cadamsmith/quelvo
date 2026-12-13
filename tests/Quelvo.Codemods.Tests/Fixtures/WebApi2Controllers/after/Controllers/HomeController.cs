using Microsoft.AspNetCore.Mvc;

namespace Kennel.Web.Controllers
{
    public class HomeController : Controller
    {
        public IActionResult Index()
        {
            return View();
        }
    }
}
