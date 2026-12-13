namespace Quay.Diagnostics
{
    public static class Trace
    {
        public static object Request() => System.Web.HttpContext.Current?.Items["trace"];
    }
}
