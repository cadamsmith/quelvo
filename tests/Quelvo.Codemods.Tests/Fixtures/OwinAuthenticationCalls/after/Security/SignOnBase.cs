using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;

namespace Tidewater.Desk.Security
{
    public abstract class SignOnBase : ISignOn
    {
        public abstract Task SignIn(string username, string returnUrl = null, bool remember = false);
        public abstract Task SignOut();

        public IEnumerable<Claim> ClaimsFor(string username)
        {
            return new[] { new Claim(ClaimTypes.Name, username) };
        }
    }
}
