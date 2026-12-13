using System.IO;
using System.Threading.Tasks;
using System.Xml;

namespace Quay.Portal.Handlers
{
    /// <summary>Serves the plot feed.</summary>
    public class FeedEndpoint
    {
        private const string Empty = "<rss/>";

        public async Task ProcessRequestAsync(HttpContext context)
        {
            context.Response.ContentType = "application/rss+xml";
            context.Response.AppendHeader("Content-Disposition", "inline; filename=rss.xml");
            if (context.Request.Query["empty"] == "1")
            {
                context.Response.Write(Empty);
                return;
            }

            var bytes = File.ReadAllBytes("feed.xml");
            context.Response.BinaryWrite(bytes);
            context.Response.Write($"<!-- {bytes.Length} bytes -->");
            context.Response.Write(bytes.Length);
            context.Response.End();
        }

        public void WriteFeed(HttpContext context, string text)
        {
            var response = context.Response;
            response.AddHeader("Cache-Control", "no-cache");
            using (var writer = XmlWriter.Create(response.OutputStream))
            {
                writer.WriteElementString("rss", text);
            }

            response.Write(text);
            response.Cache.SetNoStore();
            response.Redirect("/feed");
        }
    }
}
