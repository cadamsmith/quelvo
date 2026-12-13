using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using System.Security.Claims;
using System.Web;
using System.Threading.Tasks;

namespace Tidewater.Desk.Security
{
    public class CookieSignOn : SignOnBase
    {
        public override async Task SignIn(string username, string returnUrl = null, bool remember = false)
        {
            var identity = new ClaimsIdentity(ClaimsFor(username), CookieAuthenticationDefaults.AuthenticationScheme);
            var properties = new AuthenticationProperties { IsPersistent = remember, RedirectUri = returnUrl };
            await CurrentHttpContext.Value.SignInAsync(identity.AuthenticationType, new ClaimsPrincipal(identity), properties);
        }

        public override async Task SignOut()
        {
            await CurrentHttpContext.Value.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            await CurrentHttpContext.Value.SignOutAsync("Partner");
        }

        public string CurrentName()
        {
            return CurrentHttpContext.Value.User.Identity.Name;
        }
    }
}
