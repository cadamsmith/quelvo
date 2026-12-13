using System.Configuration;

namespace LegacyShop.Web.Helpers
{
    // Synthetic fixture: settings read by string key through ConfigurationManager.
    public static class ShopSettings
    {
        public static int PageSize
        {
            get { return int.Parse(ConfigurationManager.AppSettings["Shop:PageSize"]); }
        }
    }
}
