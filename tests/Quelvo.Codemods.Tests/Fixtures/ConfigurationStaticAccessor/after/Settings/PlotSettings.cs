using System.Configuration;
using System.Web.Configuration;

namespace Orchard.Core.Settings
{
    public static class PlotSettings
    {
        public static string Season => CurrentConfiguration.Value["Season"];

        public static string Region() => CurrentConfiguration.Value["Region"];

        public static string Database => CurrentConfiguration.Value.GetConnectionString("Plots");
    }

    public class PlotReport
    {
        // Instance code is configuration-injection's: left here.
        public string Title => ConfigurationManager.AppSettings["ReportTitle"];

        public static int PageSize => int.Parse(CurrentConfiguration.Value["PageSize"] ?? "20");
    }

    public class PlotFeed
    {
        // Initializers run before any constructor, so they read through the holder too.
        private readonly string _feedUrl = CurrentConfiguration.Value["FeedUrl"];

        public string FeedToken { get; } = CurrentConfiguration.Value["FeedToken"];

        public string Describe()
        {
            // A local in instance code is configuration-injection's: left here.
            var label = ConfigurationManager.AppSettings["FeedLabel"];
            return label + _feedUrl + FeedToken;
        }
    }
}
