using System.Collections.Generic;
using System.Security.Claims;

namespace Tidewater.Desk.Security
{
    public abstract class SignOnBase : ISignOn
    {
        public abstract void SignIn(string username, string returnUrl = null, bool remember = false);
        public abstract void SignOut();

        public IEnumerable<Claim> ClaimsFor(string username)
        {
            return new[] { new Claim(ClaimTypes.Name, username) };
        }
    }
}
