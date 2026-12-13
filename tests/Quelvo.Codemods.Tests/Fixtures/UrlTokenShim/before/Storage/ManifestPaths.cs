using System.Web;

namespace Harbour.Tokens.Storage
{
    public static class ManifestPaths
    {
        public static string For(string vessel, byte[] digest) =>
            $"manifests/{vessel}/{HttpServerUtility.UrlTokenEncode(digest)}.json";

        public static byte[] DigestOf(string token) => System.Web.HttpServerUtility.UrlTokenDecode(token);
    }
}
