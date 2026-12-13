using System.Web.Http;
using System.Web.Mvc;

namespace Garden.Web.Controllers
{
    /// <summary>Old API kept for reference; never routed in MVC 5.</summary>
    [Microsoft.AspNetCore.Mvc.NonController]
    public class PlantsController2 : Controller
    {
        public ActionResult Index() => Content("plants");
    }

    [Microsoft.AspNetCore.Mvc.NonController]
    [Authorize]
    [RoutePrefix("api/seeds")]
    public class SeedsApi : ApiController
    {
        public string Get() => "seeds";
    }

    public class PlantsController : Controller
    {
        public ActionResult Index() => View();
    }

    public abstract class GardenBase : Controller
    {
    }

    [Microsoft.AspNetCore.Mvc.NonController]
    public class Harvest : GardenControllerBase
    {
    }

    [Microsoft.AspNetCore.Mvc.NonController]
    public class GardenControllerBase : Controller
    {
    }

    public class SoilReport
    {
    }
}
