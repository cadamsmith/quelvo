using System;
using System.Runtime.Caching;

namespace Orchard.Core.Caching;

public class PlotCache
{
    private readonly ObjectCache _cache = MemoryCache.Default;

    public object? Get(string key) => _cache.Get(key);
}
