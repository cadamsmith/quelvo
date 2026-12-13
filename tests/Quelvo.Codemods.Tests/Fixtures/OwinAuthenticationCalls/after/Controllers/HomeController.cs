using System.Web.Mvc;
using Microsoft.AspNetCore.Authentication;
using Tidewater.Desk.Security;
using System.Threading.Tasks;

namespace Tidewater.Desk.Controllers
{
    public class HomeController : Controller
    {
        public ISignOn SignOn { get; set; }

        [HttpPost]
        public async Task<ActionResult> LogOn(string username, string returnUrl)
        {
            await SignOn.SignIn(username, returnUrl, false);
            return Redirect(returnUrl);
        }

        public async Task<ActionResult> LogOff()
        {
            await SignOn.SignOut();
            return RedirectToAction("Index");
        }

        public async Task<ActionResult> External(string provider, string returnUrl)
        {
            var properties = new AuthenticationProperties { RedirectUri = returnUrl };
            await Request.HttpContext.ChallengeAsync(provider, properties);
            return new EmptyResult();
        }
    }
}
