using Microsoft.AspNetCore.Mvc;

namespace Quay.Web.Controllers
{
    public class BerthsController : BaseController
    {
        protected override void OnException(ExceptionContext filterContext)
        {
            base.OnException(filterContext);
            filterContext.Result = new ContentResult { Content = filterContext.Exception.Message };
            filterContext.ExceptionHandled = true;
        }
    }
}
