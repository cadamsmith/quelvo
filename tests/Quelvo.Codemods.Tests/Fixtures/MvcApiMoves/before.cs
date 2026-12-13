using System.Linq;
using System.Net;
using System.Web.Mvc;
using Garden.Web.Models;

namespace Garden.Web.Controllers
{
    [Authorize(Roles = "Gardener")]
    public class PlantsController : Controller
    {
        private readonly IPlantStore store;

        public PlantsController(IPlantStore store)
        {
            this.store = store;
        }

        public ActionResult Details(int? id)
        {
            if (id == null)
            {
                return new HttpStatusCodeResult(HttpStatusCode.BadRequest);
            }

            var plant = store.Find(id.Value);
            if (plant == null)
            {
                return HttpNotFound();
            }

            ViewBag.Beds = new SelectList(store.Beds(), "Id", "Name");
            return View(plant);
        }

        [HttpPost]
        public ActionResult Edit([Bind(Include = "Id,Name,BedId")] Plant plant)
        {
            if (!store.CanEdit(plant))
            {
                return new HttpStatusCodeResult(HttpStatusCode.Conflict);
            }

            plant.PictureUri = Url.RouteUrl("PlantPicture", new { id = plant.Id }, this.Request.Url.Scheme);
            store.Save(plant);
            return RedirectToAction("Index");
        }

        public ActionResult Archived()
        {
            return new HttpStatusCodeResult(HttpStatusCode.Gone, "Archived plants were removed");
        }

        public JsonResult Names(string term)
        {
            return Json(store.Find(term).Select(p => new
            {
                p.Id,
                p.Name,
            }), JsonRequestBehavior.AllowGet);
        }
    }

    public class RequireBedAttribute : ActionFilterAttribute
    {
        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            if (!filterContext.ActionParameters.ContainsKey("bedId"))
            {
                filterContext.Result = new HttpStatusCodeResult(400);
            }
            else if (filterContext.ActionParameters["bedId"] == null)
            {
                filterContext.Result = new HttpNotFoundResult();
            }
        }
    }
}
