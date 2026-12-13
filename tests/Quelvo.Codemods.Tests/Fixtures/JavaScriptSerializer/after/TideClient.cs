using System.Collections.Generic;
using Newtonsoft.Json;

namespace Harbor.Shared
{
    public static class TideClient
    {
        public static bool IsOpen(string body)
        {
            var document = JsonConvert.DeserializeObject<Dictionary<string, object>>(body);
            object open;
            return document != null && document.TryGetValue("open", out open) && open is bool && (bool)open;
        }
    }
}
