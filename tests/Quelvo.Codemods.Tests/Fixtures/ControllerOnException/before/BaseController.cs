using System;
using Microsoft.AspNetCore.Mvc;

namespace Quay.Web.Controllers
{
    public abstract class BaseController : Controller
    {
        protected override void OnException(ExceptionContext filterContext)
        {
            Trace.Error(filterContext.Exception);
            base.OnException(filterContext);
        }
    }
}
