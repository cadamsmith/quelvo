using System.IO;
using System.Web;
using System.Web.Hosting;
using System;

namespace Quay.Shared.Data
{
    /// <summary>Reads and writes the archive files.</summary>
    public class ArchiveStore
    {
        private readonly string _folder;

        public ArchiveStore(string storageLocation)
        {
            _folder = CurrentWebHostEnvironment.MapPath(storageLocation);
        }

        public static string LogFile(string location) =>
            CurrentWebHostEnvironment.MapPath(Path.Combine(location, "archive.log"));

        public bool Precompiled() => File.Exists(Path.Combine(CurrentWebHostEnvironment.ApplicationPhysicalPath, "PrecompiledApp.config"));

        public string Plugins() => Path.Combine(AppContext.BaseDirectory, "plugins");

        public string Root() => CurrentWebHostEnvironment.ApplicationPhysicalPath + "archive";

        public string Home() => VirtualPathUtility.AppendTrailingSlash(HttpRuntime.AppDomainAppVirtualPath);

        public static bool Hosted() => CurrentWebHostEnvironment.IsConfigured && !CurrentWebHostEnvironment.IsDevelopmentEnvironment;

        public static string Root(string file) => CurrentWebHostEnvironment.ApplicationPhysicalPath + file;

        public static void Register(IRegisteredObject task) => HostingEnvironment.RegisterObject(task);
    }
}
