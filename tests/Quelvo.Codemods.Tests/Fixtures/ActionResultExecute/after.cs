using System;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;

namespace Orchard.Web.Infrastructure
{
    /// <summary>Writes its value with Json.NET.</summary>
    public class NewtonsoftResult : ActionResult
    {
        private readonly object value;

        public NewtonsoftResult(object value)
        {
            this.value = value;
        }

        public override async Task ExecuteResultAsync(ActionContext context)
        {
            if (context == null)
            {
                throw new ArgumentNullException("context");
            }

            var response = context.HttpContext.Response;
            response.ContentType = "application/json; charset=utf-8";
            await response.WriteAsync(JsonConvert.SerializeObject(value));
        }
    }

    /// <summary>A bare status code.</summary>
    public class TeapotResult : ActionResult
    {
        public override void ExecuteResult(ActionContext context)
        {
            context.HttpContext.Response.StatusCode = 418;
        }
    }
}
