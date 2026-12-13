using System.IO;
using System.Web;
using System.Web.Hosting;

namespace Quay.Shared.Data
{
    /// <summary>Reads and writes the archive files.</summary>
    public class ArchiveStore
    {
        private readonly string _folder;

        public ArchiveStore(string storageLocation)
        {
            _folder = HostingEnvironment.MapPath(storageLocation);
        }

        public static string LogFile(string location) =>
            System.Web.Hosting.HostingEnvironment.MapPath(Path.Combine(location, "archive.log"));

        public bool Precompiled() => File.Exists(Path.Combine(HttpRuntime.AppDomainAppPath, "PrecompiledApp.config"));

        public string Plugins() => Path.Combine(HttpRuntime.BinDirectory, "plugins");

        public string Root() => HttpRuntime.AppDomainAppPath + "archive";

        public string Home() => VirtualPathUtility.AppendTrailingSlash(HttpRuntime.AppDomainAppVirtualPath);

        public static bool Hosted() => HostingEnvironment.IsHosted && !HostingEnvironment.IsDevelopmentEnvironment;

        public static string Root(string file) => HostingEnvironment.ApplicationPhysicalPath + file;

        public static void Register(IRegisteredObject task) => HostingEnvironment.RegisterObject(task);
    }
}
