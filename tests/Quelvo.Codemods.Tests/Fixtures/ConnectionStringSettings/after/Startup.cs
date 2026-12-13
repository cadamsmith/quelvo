using System;
using System.Configuration;

namespace Quay.Web
{
    public static class Startup
    {
        public static void CheckDatabase()
        {
            var berths = global::Quay.Web.ConfiguredConnectionString.Get("BerthsDb");
            if (berths.ProviderName.ToLowerInvariant() == "system.data.sqlite"
                && !berths.ConnectionString.ToLowerInvariant().Contains("binaryguid=false"))
            {
                throw new ConfigurationErrorsException("The SQLite connection string needs BinaryGUID=false.");
            }
        }
    }
}
