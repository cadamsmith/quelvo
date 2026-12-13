using System.Web.Http;

namespace Kennel.Web.Controllers.Api
{
    public class KennelsController : ApiController
    {
        [Route("api/kennels/open")]
        public IHttpActionResult GetOpen()
        {
            return Ok(new[] { 1, 2 });
        }

        public IHttpActionResult Get(int? id)
        {
            return Ok(id);
        }
    }
}
