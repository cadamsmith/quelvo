using System.Web.Mvc;
using Harbour.Portal.Web.Filters;

namespace Harbour.Portal.Web.Controllers
{
    [IpGate]
    [BerthCulture(Order = 2)]
    public class BerthController : Controller
    {
    }
}
