using System.Configuration;
using System.Web.Configuration;

namespace Orchard.Core.Settings
{
    public static class PlotSettings
    {
        public static string Season => WebConfigurationManager.AppSettings["Season"];

        public static string Region() => ConfigurationManager.AppSettings.Get("Region");

        public static string Database => System.Configuration.ConfigurationManager.ConnectionStrings["Plots"].ConnectionString;
    }

    public class PlotReport
    {
        // Instance code is configuration-injection's: left here.
        public string Title => ConfigurationManager.AppSettings["ReportTitle"];

        public static int PageSize => int.Parse(WebConfigurationManager.AppSettings["PageSize"] ?? "20");
    }

    public class PlotFeed
    {
        // Initializers run before any constructor, so they read through the holder too.
        private readonly string _feedUrl = ConfigurationManager.AppSettings["FeedUrl"];

        public string FeedToken { get; } = WebConfigurationManager.AppSettings["FeedToken"];

        public string Describe()
        {
            // A local in instance code is configuration-injection's: left here.
            var label = ConfigurationManager.AppSettings["FeedLabel"];
            return label + _feedUrl + FeedToken;
        }
    }
}
