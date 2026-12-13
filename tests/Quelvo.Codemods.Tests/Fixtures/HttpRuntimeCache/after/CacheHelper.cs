using System;
using System.Web;
using System.Runtime.Caching;

namespace Quay.Shared
{
    public static class CacheHelper
    {
        public static T GetOrAdd<T>(string key, int minutes, Func<T> load) where T : class
        {
            var cache = MemoryCache.Default;
            var cached = cache[key] as T;
            if (cached != null)
            {
                return cached;
            }

            var loaded = load();
            cache.Set(key, loaded, DateTime.UtcNow.AddMinutes(minutes));
            return loaded;
        }
    }
}
