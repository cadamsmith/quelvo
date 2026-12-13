using System;
using System.IO;
using Microsoft.AspNetCore.Hosting;

namespace Quay.Shared
{
    /// <summary>
    /// Was HostingEnvironment and HttpRuntime in library and static code (ADR 0171): the app's environment, set once at
    /// startup with Configure(app.Environment).
    /// </summary>
    public static class CurrentWebHostEnvironment
    {
        private static IWebHostEnvironment environment;

        public static void Configure(IWebHostEnvironment value)
        {
            environment = value ?? throw new ArgumentNullException(nameof(value));
        }

        public static IWebHostEnvironment Value =>
            environment ?? throw new InvalidOperationException("Call CurrentWebHostEnvironment.Configure(app.Environment) once at startup, in Program.cs.");

        /// <summary>Was HostingEnvironment.IsHosted (ADR 0172): whether the web app has set the environment.</summary>
        public static bool IsConfigured => environment != null;

        /// <summary>
        /// Was HostingEnvironment.ApplicationPhysicalPath and HttpRuntime.AppDomainAppPath (ADR 0172): the content root,
        /// ending in one directory separator as they did.
        /// </summary>
        public static string ApplicationPhysicalPath => Path.TrimEndingDirectorySeparator(Value.ContentRootPath) + Path.DirectorySeparatorChar;

        /// <summary>Was HostingEnvironment.IsDevelopmentEnvironment (ADR 0172): the Development environment.</summary>
        public static bool IsDevelopmentEnvironment => Value.EnvironmentName == "Development";

        /// <summary>
        /// Was HostingEnvironment.MapPath (ADR 0091): a "~" path under the content root, or under the web root when its
        /// first folder is there and not in the content root. Paths that don't start with "~/" throw.
        /// </summary>
        public static string MapPath(string virtualPath)
        {
            var path = (virtualPath ?? throw new ArgumentNullException(nameof(virtualPath))).Replace('\\', '/');
            if (path is "~" or "~/")
            {
                return Value.ContentRootPath;
            }

            if (!path.StartsWith("~/", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Not an app-relative (~/) path: {virtualPath}", nameof(virtualPath));
            }

            var relative = path[2..];
            var folder = relative.Split('/')[0];
            var underWebRoot = !folder.Equals("App_Data", StringComparison.OrdinalIgnoreCase)
                && Value.WebRootPath is { } webRoot && Directory.Exists(Path.Combine(webRoot, folder))
                && !Directory.Exists(Path.Combine(Value.ContentRootPath, folder));
            return Path.Combine(underWebRoot ? Value.WebRootPath : Value.ContentRootPath, relative);
        }
    }
}
