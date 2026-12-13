using System.IO;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using System;

namespace Garden.Web.Infrastructure
{
    /// <summary>Writes plant labels under a folder named in configuration (a "~/" path).</summary>
    public static class LabelFiles
    {
        public static string Write(IWebHostEnvironment environment, string name, string text)
        {
            var folder = MapVirtualPath(environment, GardenSettings.LabelFolder);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name + ".txt");
            File.WriteAllText(path, text);
            return path;
        }

        /// <summary>
        /// Was Server.MapPath for a path known only at run time (ADR 0091): a "~" path under the content root, or under the
        /// web root when its first folder is there and not in the content root. MapPath also took paths relative to the
        /// request; those throw here. Like MapPath, it takes "\" as well as "/" ("~\App_Data\x").
        /// </summary>
        private static string MapVirtualPath(IWebHostEnvironment environment, string virtualPath)
        {
            var path = virtualPath.Replace('\\', '/');
            if (path is "~" or "~/")
            {
                return environment.ContentRootPath;
            }

            if (!path.StartsWith("~/", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Not an app-relative (~/) path: {virtualPath}", nameof(virtualPath));
            }

            var relative = path[2..];
            var folder = relative.Split('/')[0];
            var underWebRoot = !folder.Equals("App_Data", StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(Path.Combine(environment.WebRootPath, folder))
                && !Directory.Exists(Path.Combine(environment.ContentRootPath, folder));
            return Path.Combine(underWebRoot ? environment.WebRootPath : environment.ContentRootPath, relative);
        }
    }
}
