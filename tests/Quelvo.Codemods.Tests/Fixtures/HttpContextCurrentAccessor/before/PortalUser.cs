using System.Web;

namespace Quay.Portal
{
    public static class PortalUser
    {
        public static string Name
        {
            get
            {
                var context = HttpContext.Current;
                return context != null && context.User.Identity.IsAuthenticated ? context.User.Identity.Name : "";
            }
        }

        public static bool IsAjax(HttpRequest request) => request.Headers["X-Requested-With"] == "XMLHttpRequest";
    }
}
