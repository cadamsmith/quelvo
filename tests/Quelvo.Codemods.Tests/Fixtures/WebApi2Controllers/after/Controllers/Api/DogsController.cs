using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using Microsoft.AspNetCore.Mvc;
using Kennel.Web.Models;

namespace Kennel.Web.Controllers.Api
{
    /// <summary>Dogs staying at the kennel.</summary>
    [Route("api/[controller]")]
    public class DogsController : ControllerBase
    {
        private static readonly List<Dog> Dogs = new List<Dog>();

        // GET api/dogs
        [HttpGet]
        public IEnumerable<Dog> Get()
        {
            return Dogs;
        }

        [HttpGet("{id}")]
        public IActionResult Get(int id)
        {
            var dog = Dogs.FirstOrDefault(d => d.Id == id);
            if (dog == null)
            {
                return NotFound();
            }

            return Ok(dog);
        }

        [HttpPost]
        public IActionResult Post([FromBody] Dog dog)
        {
            if (dog == null)
            {
                return StatusCode(500);
            }

            Dogs.Add(dog);
            return StatusCode((int)HttpStatusCode.Accepted);
        }

        [HttpPut("{id}")]
        public IActionResult PutDog(int id, [FromBody] Dog dog)
        {
            return StatusCode((int)HttpStatusCode.Conflict);
        }

        [HttpDelete("{id}")]
        public IActionResult Remove(int id)
        {
            Dogs.RemoveAll(d => d.Id == id);
            return Ok();
        }

        [HttpGet]
        public IEnumerable<Dog> GetBySize([FromQuery] Size size, int? limit = null)
        {
            return Dogs.Where(d => d.Size == size).Take(limit ?? 10);
        }

        [HttpPost("{id}")]
        public IActionResult Archive(int id)
        {
            Dogs.RemoveAll(d => d.Id == id);
            return Ok();
        }

        [HttpGet]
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
