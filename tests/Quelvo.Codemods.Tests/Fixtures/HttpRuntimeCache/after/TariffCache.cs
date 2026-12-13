using System;
using System.Web;
using System.Runtime.Caching;

namespace Quay.Shared
{
    public static class TariffCache
    {
        public static decimal? Rate(string code)
        {
            return MemoryCache.Default["Tariff:" + code] as decimal?;
        }

        public static void Store(string code, decimal rate)
        {
            MemoryCache.Default.Set("Tariff:" + code, rate, DateTime.UtcNow.AddMinutes(30));
        }

        public static void Keep(string code, string note)
        {
            MemoryCache.Default.Set("Note:" + code, note, new CacheItemPolicy { SlidingExpiration = TimeSpan.FromMinutes(5) });
            MemoryCache.Default["Seen:" + code] = DateTime.UtcNow;
            MemoryCache.Default.Set("Last", code, ObjectCache.InfiniteAbsoluteExpiration);
        }

        public static void Forget(string code)
        {
            MemoryCache.Default.Remove("Tariff:" + code);
        }
    }
}
