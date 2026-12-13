using System.Configuration;

namespace Garden.Web.Infrastructure
{
    public static class GardenSettings
    {
        public static string LabelFolder => ConfigurationManager.AppSettings["Garden:LabelFolder"] ?? "~/App_Data/labels";
    }
}
