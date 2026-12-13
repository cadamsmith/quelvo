using System.Web;

namespace Harbour.Tokens.Storage
{
    public static class ManifestPaths
    {
        public static string For(string vessel, byte[] digest) =>
            $"manifests/{vessel}/{UrlToken.Encode(digest)}.json";

        public static byte[] DigestOf(string token) => UrlToken.Decode(token);
    }
}
