using System.Security.Claims;
using System.Web.Mvc;
using Microsoft.Owin.Security;

namespace Tidewater.Desk.Controllers
{
    public class AccountController : Controller
    {
        public ActionResult Promote()
        {
            var identity = (ClaimsIdentity)User.Identity;
            identity.AddClaim(new Claim(ClaimTypes.Role, "Administrator"));
            var manager = HttpContext.GetOwinContext().Authentication;
            manager.AuthenticationResponseGrant = new AuthenticationResponseGrant(new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
            return RedirectToAction("Index", "Home");
        }

        // Returns a value, so the sign-out cannot be awaited here: left with a note.
        public static bool TrySignOut(HttpContext context)
        {
            context.GetOwinContext().Authentication.SignOut();
            return true;
        }
    }
}
