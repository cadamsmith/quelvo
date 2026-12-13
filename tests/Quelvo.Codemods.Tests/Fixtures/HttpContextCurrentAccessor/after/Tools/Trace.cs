using Quay.Portal;

namespace Quay.Diagnostics
{
    public static class Trace
    {
        public static object Request() => CurrentHttpContext.Value?.Items["trace"];
    }
}
