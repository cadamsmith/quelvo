using System;
using Microsoft.AspNetCore.Http;

namespace Quay.Portal
{
    /// <summary>
    /// Was HttpContext.Current (ADR 0096): the current request, or null outside one. The app sets the accessor once at
    /// startup, after builder.Services.AddHttpContextAccessor(), with
    /// Configure(app.Services.GetRequiredService&lt;IHttpContextAccessor&gt;()).
    /// </summary>
    public static class CurrentHttpContext
    {
        private static IHttpContextAccessor accessor;

        public static void Configure(IHttpContextAccessor httpContextAccessor)
        {
            accessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));
        }

        public static HttpContext Value
        {
            get
            {
                if (accessor == null)
                {
                    throw new InvalidOperationException("Call CurrentHttpContext.Configure(IHttpContextAccessor) once at startup, in Program.cs.");
                }

                return accessor.HttpContext;
            }
        }
    }
}
