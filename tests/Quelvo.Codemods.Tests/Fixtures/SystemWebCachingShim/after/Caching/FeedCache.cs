using System;
using System.Web;
using Quay.Shared.SystemWebCaching;

namespace Quay.Shared.Caching
{
    /// <summary>Caches the plot feeds, keyed by plot.</summary>
    public class FeedCache
    {
        private readonly Cache _cache;

        public FeedCache()
            : this(global::Quay.Shared.SystemWebCaching.Cache.Current)
        {
        }

        public FeedCache(Cache cache)
        {
            _cache = cache;
        }

        public object Add(string key, object value, CacheDependency dependencies, CacheItemPriority priority, CacheItemRemovedCallback removed) =>
            _cache.Add(key, value, dependencies, Cache.NoAbsoluteExpiration, TimeSpan.FromMinutes(10), priority, removed);

        public void Keep(string key, string file, object value) =>
            _cache.Insert(key, value, new CacheDependency(file), global::Quay.Shared.SystemWebCaching.Cache.NoAbsoluteExpiration,
                Cache.NoSlidingExpiration, CacheItemPriority.Low, null);

        public int Count => _cache.Count;
    }
}
