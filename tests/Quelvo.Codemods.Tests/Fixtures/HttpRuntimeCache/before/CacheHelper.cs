using System;
using System.Web;
using System.Web.Caching;

namespace Quay.Shared
{
    public static class CacheHelper
    {
        public static T GetOrAdd<T>(string key, int minutes, Func<T> load) where T : class
        {
            var cache = HttpContext.Current.Cache;
            var cached = cache[key] as T;
            if (cached != null)
            {
                return cached;
            }

            var loaded = load();
            cache.Insert(key, loaded, null, DateTime.UtcNow.AddMinutes(minutes), Cache.NoSlidingExpiration);
            return loaded;
        }
    }
}
