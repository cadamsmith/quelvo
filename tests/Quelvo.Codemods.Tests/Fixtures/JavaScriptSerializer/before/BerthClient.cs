using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace Harbor.Shared
{
    public class Berth
    {
        public string Name { get; set; }
        public int Length { get; set; }
    }

    public static class BerthClient
    {
        public static Berth Parse(string json)
        {
            var serializer = new JavaScriptSerializer();
            return serializer.Deserialize<Berth>(json);
        }

        public static List<string> Tags(string json)
        {
            var serializer = new JavaScriptSerializer();
            var document = serializer.Deserialize<Dictionary<string, object>>(json) ?? new Dictionary<string, object>();
            object raw;
            return document.TryGetValue("tags", out raw) && raw is IEnumerable && !(raw is string)
                ? ((IEnumerable)raw).Cast<object>().Select(t => t.ToString()).ToList()
                : new List<string>();
        }
    }
}
