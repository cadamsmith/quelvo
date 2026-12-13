using System.Web.Mvc;
using System.Web.SessionState;

namespace Harbour.Portal.Web.Controllers
{
    [SessionState(SessionStateBehavior.Disabled)] //Disabled so tide requests run in parallel
    public class TideController : Controller
    {
        public ActionResult Now() => Json(1, JsonRequestBehavior.AllowGet);
    }

    [Authorize]
    [SessionState(SessionStateBehavior.Required)]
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
