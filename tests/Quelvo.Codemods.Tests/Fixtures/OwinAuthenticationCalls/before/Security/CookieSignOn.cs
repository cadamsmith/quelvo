using Microsoft.Owin.Security;
using Microsoft.Owin.Security.Cookies;
using System.Security.Claims;
using System.Web;

namespace Tidewater.Desk.Security
{
    public class CookieSignOn : SignOnBase
    {
        public override void SignIn(string username, string returnUrl = null, bool remember = false)
        {
            var identity = new ClaimsIdentity(ClaimsFor(username), CookieAuthenticationDefaults.AuthenticationType);
            var properties = new AuthenticationProperties { IsPersistent = remember, RedirectUri = returnUrl };
            CurrentHttpContext.Value.GetOwinContext().Authentication.SignIn(properties, identity);
        }

        public override void SignOut()
        {
            CurrentHttpContext.Value.GetOwinContext().Authentication.SignOut(CookieAuthenticationDefaults.AuthenticationType, "Partner");
        }

        public string CurrentName()
        {
            return CurrentHttpContext.Value.GetOwinContext().Authentication.User.Identity.Name;
        }
    }
}
