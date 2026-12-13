using System.Web.Script.Serialization;

namespace LegacyPortal.Web.Helpers
{
    // Synthetic fixture: shows the JavaScriptSerializer pattern the scanner counts.
    public static class JsonHelper
    {
        public static string ToJson(object value)
        {
            var serializer = new JavaScriptSerializer();
            return serializer.Serialize(value);
        }

        public static T FromJson<T>(string json)
        {
            return new JavaScriptSerializer().Deserialize<T>(json);
        }
    }
}
