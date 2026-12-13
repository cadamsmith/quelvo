using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;

namespace Tidewater.Desk.Security
{
    public interface ISignOn
    {
        Task SignIn(string username, string returnUrl, bool remember);
        Task SignOut();
        IEnumerable<Claim> ClaimsFor(string username);
    }
}
