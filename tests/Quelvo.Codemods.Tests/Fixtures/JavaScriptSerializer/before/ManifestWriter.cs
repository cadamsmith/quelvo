using System.Web.Script.Serialization;

namespace Harbor.Shared
{
    public static class ManifestWriter
    {
        public static string Write(object manifest)
        {
            return new JavaScriptSerializer().Serialize(manifest);
        }
    }
}
