using System.Web.Http;
using Microsoft.AspNetCore.Mvc;

namespace Kennel.Web.Controllers.Api
{
    [RoutePrefix("api/visits")]
    public class VisitsController : ApiController
    {
        [Route("")]
        public IHttpActionResult GetAll()
        {
            return Ok();
        }

        [Route("{id:int}"), AcceptVerbs("GET", "HEAD")]
        public IHttpActionResult Find(int id)
        {
            return Ok(id);
        }

        public IHttpActionResult GetLatest()
        {
            return Ok();
        }
    }
}
