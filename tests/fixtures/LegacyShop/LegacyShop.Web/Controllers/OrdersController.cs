using System.Web;
using System.Web.Mvc;

namespace LegacyShop.Web.Controllers
{
    // Synthetic fixture: shows the HttpContext.Current pattern the scanner counts.
    public class OrdersController : Controller
    {
        public ActionResult Index()
        {
            var user = HttpContext.Current.User.Identity.Name;
            var cartId = (string)HttpContext.Current.Session["CartId"];
            ViewBag.Greeting = "Orders for " + user + " / " + cartId;
            return View();
        }
    }
}
