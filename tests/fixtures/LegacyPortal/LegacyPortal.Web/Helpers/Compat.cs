namespace LegacyPortal.Web.Helpers
{
    // Synthetic fixture: multi-targeted code. The Framework-only branch is inside #if.
    public static class Compat
    {
        public static string RequestPath()
        {
#if NET48
            return System.Web.HttpContext.Current.Request.Path;
#else
            return string.Empty;
#endif
        }
    }
}
