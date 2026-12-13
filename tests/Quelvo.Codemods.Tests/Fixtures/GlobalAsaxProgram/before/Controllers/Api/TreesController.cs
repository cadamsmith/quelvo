using Microsoft.AspNetCore.Mvc;

namespace Orchard.Web.Controllers.Api
{
    [Route("api/[controller]")]
    public class TreesController : ControllerBase
    {
        [HttpGet]
        public string[] Get()
        {
            return new[] { "Bramley", "Cox" };
        }
    }
}
