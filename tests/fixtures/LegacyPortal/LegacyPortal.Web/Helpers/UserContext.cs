using WebContext = System.Web.HttpContext;

namespace LegacyPortal.Web.Helpers
{
    // Synthetic fixture: HttpContext.Current reached through a using-alias.
    public static class UserContext
    {
        public static string Name
        {
            get { return WebContext.Current.User.Identity.Name; }
        }

        public static bool IsSignedIn
        {
            get { return WebContext.Current.User.Identity.IsAuthenticated; }
        }
    }
}
