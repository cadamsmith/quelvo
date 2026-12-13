using System.Collections.Generic;
using System.Security.Claims;

namespace Tidewater.Desk.Security
{
    public interface ISignOn
    {
        void SignIn(string username, string returnUrl, bool remember);
        void SignOut();
        IEnumerable<Claim> ClaimsFor(string username);
    }
}
