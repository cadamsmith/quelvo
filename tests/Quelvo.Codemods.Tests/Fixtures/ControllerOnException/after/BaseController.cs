using System;
using Microsoft.AspNetCore.Mvc;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Quay.Web.Controllers
{
    public abstract class BaseController : Controller, IAsyncResultFilter
    {
        protected virtual void OnException(ExceptionContext filterContext)
        {
            Trace.Error(filterContext.Exception);
        }

        /// <summary>Was part of MVC 5's OnException: an exception an action threw (ADR 0233).</summary>
        public override void OnActionExecuted(ActionExecutedContext context)
        {
            base.OnActionExecuted(context);
            if (context.Exception is { } exception && !context.ExceptionHandled)
            {
                var handling = new ExceptionContext(context, context.Filters) { Exception = exception };
                OnException(handling);
                if (handling.ExceptionHandled)
                {
                    context.ExceptionHandled = true;
                    context.Result = handling.Result;
                }
            }
        }

        /// <summary>Was part of MVC 5's OnException: an exception a result threw, before it sent anything (ADR 0233).</summary>
        public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
        {
            var executed = await next();
            if (executed.Exception is { } exception && !executed.ExceptionHandled)
            {
                var handling = new ExceptionContext(context, context.Filters) { Exception = exception };
                OnException(handling);
                if (handling.ExceptionHandled && !context.HttpContext.Response.HasStarted)
                {
                    executed.ExceptionHandled = true;
                    if (handling.Result is { } result)
                    {
                        await result.ExecuteResultAsync(context);
                    }
                }
            }
        }
    }
}
