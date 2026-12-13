using System.Web;

namespace Garden.Web.Infrastructure
{
    public static class ExportFolder
    {
        public static string Path => HttpContext.Current.Server.MapPath("~/App_Data/exports");
    }
}
