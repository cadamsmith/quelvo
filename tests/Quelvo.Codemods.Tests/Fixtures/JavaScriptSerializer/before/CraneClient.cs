using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace Harbor.Shared
{
    public static class CraneClient
    {
        public static int Load(string json)
        {
            var document = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            return document["load"] is int load ? load : 0;
        }
    }
}
