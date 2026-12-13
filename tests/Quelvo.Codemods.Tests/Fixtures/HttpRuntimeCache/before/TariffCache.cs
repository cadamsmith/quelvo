using System;
using System.Web;
using System.Web.Caching;

namespace Quay.Shared
{
    public static class TariffCache
    {
        public static decimal? Rate(string code)
        {
            return HttpRuntime.Cache["Tariff:" + code] as decimal?;
        }

        public static void Store(string code, decimal rate)
        {
            HttpRuntime.Cache.Insert("Tariff:" + code, rate, null, DateTime.UtcNow.AddMinutes(30), Cache.NoSlidingExpiration);
        }

        public static void Keep(string code, string note)
        {
            HttpRuntime.Cache.Insert("Note:" + code, note, null, Cache.NoAbsoluteExpiration, TimeSpan.FromMinutes(5));
            HttpRuntime.Cache["Seen:" + code] = DateTime.UtcNow;
            System.Web.HttpRuntime.Cache.Insert("Last", code);
        }

        public static void Forget(string code)
        {
            HttpRuntime.Cache.Remove("Tariff:" + code);
        }
    }
}
