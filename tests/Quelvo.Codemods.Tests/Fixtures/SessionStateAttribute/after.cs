using System.Web.Mvc;
using System.Web.SessionState;

namespace Harbour.Portal.Web.Controllers
{
    public class TideController : Controller
    {
        public ActionResult Now() => Json(1, JsonRequestBehavior.AllowGet);
    }

    [Authorize]
    public class BerthController : Controller
    {
        public ActionResult Index() => View(Session["berth"]);
    }

    // Reads the session, which MVC 5 did not give it: left, so a person sees it.
    [SessionState(SessionStateBehavior.ReadOnly)]
    public class CrewController : Controller
    {
        public ActionResult Index() => View(TempData["crew"]);
    }
}
