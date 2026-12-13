using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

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
            return JsonConvert.DeserializeObject<Berth>(json);
        }

        public static List<string> Tags(string json)
        {
            var document = JsonConvert.DeserializeObject<Dictionary<string, object>>(json) ?? new Dictionary<string, object>();
            object raw;
            return document.TryGetValue("tags", out raw) && raw is IEnumerable && !(raw is string)
                ? ((IEnumerable)raw).Cast<object>().Select(t => t.ToString()).ToList()
                : new List<string>();
        }
    }
}
