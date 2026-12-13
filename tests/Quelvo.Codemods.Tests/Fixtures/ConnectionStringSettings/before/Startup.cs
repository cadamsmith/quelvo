using System;
using System.Configuration;
using System.Web.Configuration;

namespace Quay.Web
{
    public static class Startup
    {
        public static void CheckDatabase()
        {
            var berths = WebConfigurationManager.ConnectionStrings["BerthsDb"];
            if (berths.ProviderName.ToLowerInvariant() == "system.data.sqlite"
                && !berths.ConnectionString.ToLowerInvariant().Contains("binaryguid=false"))
            {
                throw new ConfigurationErrorsException("The SQLite connection string needs BinaryGUID=false.");
            }
        }
    }
}
