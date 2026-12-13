using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Web.Http;
using Kennel.Web.Models;

namespace Kennel.Web.Controllers.Api
{
    /// <summary>Dogs staying at the kennel.</summary>
    public class DogsController : ApiController
    {
        private static readonly List<Dog> Dogs = new List<Dog>();

        // GET api/dogs
        public IEnumerable<Dog> Get()
        {
            return Dogs;
        }

        public IHttpActionResult Get(int id)
        {
            var dog = Dogs.FirstOrDefault(d => d.Id == id);
            if (dog == null)
            {
                return ResponseMessage(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            return Ok(dog);
        }

        public IHttpActionResult Post(Dog dog)
        {
            if (dog == null)
            {
                return InternalServerError();
            }

            Dogs.Add(dog);
            return StatusCode(HttpStatusCode.Accepted);
        }

        public IHttpActionResult PutDog(int id, [FromBody] Dog dog)
        {
            return ResponseMessage(new HttpResponseMessage(HttpStatusCode.Conflict));
        }

        [HttpDelete]
        public IHttpActionResult Remove(int id)
        {
            Dogs.RemoveAll(d => d.Id == id);
            return Ok();
        }

        public IEnumerable<Dog> GetBySize([FromUri] Size size, int? limit = null)
        {
            return Dogs.Where(d => d.Size == size).Take(limit ?? 10);
        }

        public IHttpActionResult Archive(int id)
        {
            Dogs.RemoveAll(d => d.Id == id);
            return Ok();
        }

        public HttpResponseMessage GetExport()
        {
            return new HttpResponseMessage(HttpStatusCode.OK);
        }

        [NonAction]
        public string Describe(Dog dog)
        {
            return dog.Name;
        }

        private static int Count()
        {
            return Dogs.Count;
        }
    }
}
