using System.Web.Hosting;

namespace Quay.Jobs.Services
{
    public class ChartFiles
    {
        public bool Exists(string path) => HostingEnvironment.VirtualPathProvider.FileExists(path);
    }
}
