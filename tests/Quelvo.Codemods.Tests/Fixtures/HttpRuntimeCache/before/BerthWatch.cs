using System;
using System.Web;
using System.Web.Caching;

namespace Quay.Shared
{
    public static class BerthWatch
    {
        public static void Watch(string berth, string file)
        {
            // A file dependency: no MemoryCache.Set overload takes one, so this is left.
            HttpRuntime.Cache.Insert("Berth:" + berth, file, new CacheDependency(file));
            HttpRuntime.Cache.Remove("Old:" + berth);
        }
    }
}
