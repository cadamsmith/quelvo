using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Harbor.Shared
{
    public static class TideClient
    {
        public static bool IsOpen(string body)
        {
            var document = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
            object open;
            return document != null && document.TryGetValue("open", out open) && open is bool && (bool)open;
        }
    }
}
