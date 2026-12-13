using System.Linq;
using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.Filters;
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
                return BadRequest();
            }

            var plant = store.Find(id.Value);
            if (plant == null)
            {
                return NotFound();
            }

            ViewBag.Beds = new SelectList(store.Beds(), "Id", "Name");
            return View(plant);
        }

        [HttpPost]
        public ActionResult Edit([Bind("Id,Name,BedId")] Plant plant)
        {
            if (!store.CanEdit(plant))
            {
                return StatusCode((int)HttpStatusCode.Conflict);
            }

            plant.PictureUri = Url.RouteUrl("PlantPicture", new { id = plant.Id }, this.Request.Scheme);
            store.Save(plant);
            return RedirectToAction("Index");
        }

        public ActionResult Archived()
        {
            return StatusCode((int)HttpStatusCode.Gone);
        }

        public JsonResult Names(string term)
        {
            return Json(store.Find(term).Select(p => new
            {
                p.Id,
                p.Name,
            }));
        }
    }

    public class RequireBedAttribute : ActionFilterAttribute
    {
        public override void OnActionExecuting(ActionExecutingContext filterContext)
        {
            if (!filterContext.ActionParameters.ContainsKey("bedId"))
            {
                filterContext.Result = new StatusCodeResult(400);
            }
            else if (filterContext.ActionParameters["bedId"] == null)
            {
                filterContext.Result = new NotFoundResult();
            }
        }
    }
}
