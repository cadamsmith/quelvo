using Microsoft.AspNetCore.Mvc;

namespace Kennel.Web.Controllers.Api
{
    [Route("api/visits")]
    public class VisitsController : ControllerBase
    {
        [Route("")]
        [HttpGet]
        public IActionResult GetAll()
        {
            return Ok();
        }

        [Route("{id:int}"), AcceptVerbs("GET", "HEAD")]
        public IActionResult Find(int id)
        {
            return Ok(id);
        }

        [HttpGet]
        public IActionResult GetLatest()
        {
            return Ok();
        }
    }
}
