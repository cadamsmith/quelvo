using Newtonsoft.Json;

namespace Harbor.Shared
{
    public static class ManifestWriter
    {
        public static string Write(object manifest)
        {
            return JsonConvert.SerializeObject(manifest, new JsonSerializerSettings { DateFormatHandling = DateFormatHandling.MicrosoftDateFormat, DateTimeZoneHandling = DateTimeZoneHandling.Utc, StringEscapeHandling = StringEscapeHandling.EscapeHtml });
        }
    }
}
