#nullable disable

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Caching;

namespace Quay.Shared.SystemWebCaching
{
    /// <summary>
    /// Was System.Web.Caching.Cache (ADR 0172): the application cache, over MemoryCache.Default. Every instance is the
    /// same cache, as HttpRuntime.Cache was.
    /// </summary>
    public sealed class Cache : IEnumerable
    {
        public static readonly DateTime NoAbsoluteExpiration = DateTime.MaxValue;

        public static readonly TimeSpan NoSlidingExpiration = TimeSpan.Zero;

        /// <summary>Was HttpRuntime.Cache.</summary>
        public static Cache Current { get; } = new Cache();

        private static MemoryCache Store => MemoryCache.Default;

        public int Count => (int)Store.GetCount();

        public long EffectivePrivateBytesLimit => Store.CacheMemoryLimit;

        public long EffectivePercentagePhysicalMemoryLimit => Store.PhysicalMemoryLimit;

        public object this[string key]
        {
            get => Get(key);
            set => Insert(key, value);
        }

        public object Get(string key) => Store.Get(key);

        public object Remove(string key) => Store.Remove(key);

        public void Insert(string key, object value) => Insert(key, value, null);

        public void Insert(string key, object value, CacheDependency dependencies) =>
            Insert(key, value, dependencies, NoAbsoluteExpiration, NoSlidingExpiration);

        public void Insert(string key, object value, CacheDependency dependencies, DateTime absoluteExpiration, TimeSpan slidingExpiration) =>
            Insert(key, value, dependencies, absoluteExpiration, slidingExpiration, CacheItemPriority.Default, null);

        public void Insert(string key, object value, CacheDependency dependencies, DateTime absoluteExpiration, TimeSpan slidingExpiration,
            CacheItemPriority priority, CacheItemRemovedCallback onRemoveCallback) =>
            Store.Set(key, value, Policy(dependencies, absoluteExpiration, slidingExpiration, priority, onRemoveCallback));

        /// <summary>Adds the item unless the key is there, and returns the item that was there (null when added), as before.</summary>
        public object Add(string key, object value, CacheDependency dependencies, DateTime absoluteExpiration, TimeSpan slidingExpiration,
            CacheItemPriority priority, CacheItemRemovedCallback onRemoveCallback) =>
            Store.AddOrGetExisting(key, value, Policy(dependencies, absoluteExpiration, slidingExpiration, priority, onRemoveCallback));

        /// <summary>A snapshot of the entries, as DictionaryEntry items.</summary>
        public IDictionaryEnumerator GetEnumerator()
        {
            var entries = new Hashtable();
            foreach (var entry in Store)
            {
                entries[entry.Key] = entry.Value;
            }

            return entries.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private static CacheItemPolicy Policy(CacheDependency dependencies, DateTime absoluteExpiration, TimeSpan slidingExpiration,
            CacheItemPriority priority, CacheItemRemovedCallback onRemoveCallback)
        {
            var policy = new CacheItemPolicy
            {
                Priority = priority == CacheItemPriority.NotRemovable
                    ? System.Runtime.Caching.CacheItemPriority.NotRemovable
                    : System.Runtime.Caching.CacheItemPriority.Default,
            };
            if (absoluteExpiration != NoAbsoluteExpiration)
            {
                policy.AbsoluteExpiration = absoluteExpiration;
            }

            if (slidingExpiration != NoSlidingExpiration)
            {
                policy.SlidingExpiration = slidingExpiration;
            }

            foreach (var monitor in dependencies?.Monitors ?? [])
            {
                policy.ChangeMonitors.Add(monitor);
            }

            if (onRemoveCallback != null)
            {
                policy.RemovedCallback = arguments => onRemoveCallback(arguments.CacheItem.Key, arguments.CacheItem.Value, arguments.RemovedReason switch
                {
                    CacheEntryRemovedReason.Removed => CacheItemRemovedReason.Removed,
                    CacheEntryRemovedReason.Expired => CacheItemRemovedReason.Expired,
                    CacheEntryRemovedReason.ChangeMonitorChanged => CacheItemRemovedReason.DependencyChanged,
                    _ => CacheItemRemovedReason.Underused,
                });
            }

            return policy;
        }
    }

    /// <summary>Was System.Web.Caching.CacheDependency (ADR 0172): files (HostFileChangeMonitor) or cache keys. One item each, as before.</summary>
    public class CacheDependency : IDisposable
    {
        public CacheDependency(string filename)
            : this(new[] { filename })
        {
        }

        public CacheDependency(string[] filenames)
            : this(filenames, null)
        {
        }

        public CacheDependency(string[] filenames, string[] cachekeys)
        {
            var monitors = new List<ChangeMonitor>();
            if (filenames?.Length > 0)
            {
                monitors.Add(new HostFileChangeMonitor(filenames.ToList()));
            }

            if (cachekeys?.Length > 0)
            {
                monitors.Add(MemoryCache.Default.CreateCacheEntryChangeMonitor(cachekeys));
            }

            Monitors = monitors;
        }

        public IReadOnlyList<ChangeMonitor> Monitors { get; }

        public bool HasChanged => Monitors.Any(m => m.HasChanged);

        public void Dispose()
        {
            foreach (var monitor in Monitors)
            {
                monitor.Dispose();
            }
        }
    }

    /// <summary>Was System.Web.Caching.CacheItemPriority (ADR 0172). MemoryCache keeps only NotRemovable apart.</summary>
    public enum CacheItemPriority
    {
        Low = 1,
        BelowNormal = 2,
        Normal = 3,
        Default = 3,
        AboveNormal = 4,
        High = 5,
        NotRemovable = 6,
    }

    /// <summary>Was System.Web.Caching.CacheItemRemovedReason (ADR 0172).</summary>
    public enum CacheItemRemovedReason
    {
        Removed = 1,
        Expired = 2,
        Underused = 3,
        DependencyChanged = 4,
    }

    /// <summary>Was System.Web.Caching.CacheItemRemovedCallback (ADR 0172).</summary>
    public delegate void CacheItemRemovedCallback(string key, object value, CacheItemRemovedReason reason);
}
