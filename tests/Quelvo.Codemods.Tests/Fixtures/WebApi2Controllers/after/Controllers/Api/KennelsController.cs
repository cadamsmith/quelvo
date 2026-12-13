using Microsoft.AspNetCore.Mvc;

namespace Kennel.Web.Controllers.Api
{
    public class KennelsController : ControllerBase
    {
        [Route("api/kennels/open")]
        [HttpGet]
        public IActionResult GetOpen()
        {
            return Ok(new[] { 1, 2 });
        }

        [HttpGet("api/[controller]/{id?}")]
        public IActionResult Get(int? id)
        {
            return Ok(id);
        }
    }
}
