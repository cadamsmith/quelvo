using System.Web.Mvc;
using Microsoft.Owin.Security;
using Tidewater.Desk.Security;

namespace Tidewater.Desk.Controllers
{
    public class HomeController : Controller
    {
        public ISignOn SignOn { get; set; }

        [HttpPost]
        public ActionResult LogOn(string username, string returnUrl)
        {
            SignOn.SignIn(username, returnUrl, false);
            return Redirect(returnUrl);
        }

        public ActionResult LogOff()
        {
            SignOn.SignOut();
            return RedirectToAction("Index");
        }

        public ActionResult External(string provider, string returnUrl)
        {
            var properties = new AuthenticationProperties { RedirectUri = returnUrl };
            Request.GetOwinContext().Authentication.Challenge(properties, provider);
            return new EmptyResult();
        }
    }
}
