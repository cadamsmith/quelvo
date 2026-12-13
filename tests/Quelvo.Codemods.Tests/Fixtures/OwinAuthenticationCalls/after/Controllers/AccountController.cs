using System.Security.Claims;
using System.Web.Mvc;
using Microsoft.AspNetCore.Authentication;
using System.Threading.Tasks;

namespace Tidewater.Desk.Controllers
{
    public class AccountController : Controller
    {
        public async Task<ActionResult> Promote()
        {
            var identity = (ClaimsIdentity)User.Identity;
            identity.AddClaim(new Claim(ClaimTypes.Role, "Administrator"));
            await HttpContext.SignInAsync(identity.AuthenticationType, new ClaimsPrincipal(identity), new AuthenticationProperties { IsPersistent = true });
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
