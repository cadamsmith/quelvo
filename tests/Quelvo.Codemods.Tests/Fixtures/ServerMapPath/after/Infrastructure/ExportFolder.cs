using System.Web;
using Microsoft.AspNetCore.Hosting;
using System.IO;

namespace Garden.Web.Infrastructure
{
    public static class ExportFolder
    {
        public static string Path => System.IO.Path.Combine(CurrentWebHostEnvironment.Value.ContentRootPath, "App_Data/exports");
    }
}
