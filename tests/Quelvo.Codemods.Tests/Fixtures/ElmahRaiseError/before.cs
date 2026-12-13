using System;
using System.Threading.Tasks;
using System.Web.Mvc;
using Elmah;

namespace Harbour.Portal.Web.Controllers
{
    public class TideController : Controller
    {
        public ActionResult Today()
        {
            try { return View(TideTable.Today()); }
            catch (Exception ex)
            {
                ErrorSignal.FromCurrentContext().Raise(ex);
                return View("Unavailable");
            }
        }

        public async Task<ActionResult> Week()
        {
            try { return View(await TideTable.WeekAsync()); }
            catch (Exception ex)
            {
                Elmah.ErrorSignal.FromContext(System.Web.HttpContext.Current).Raise(ex);
                return View("Unavailable");
            }
        }
    }

    public static class TideTable
    {
        // No request in reach: left to fail to compile.
        public static void Report(Exception ex) => ErrorSignal.FromCurrentContext().Raise(ex);
    }
}
