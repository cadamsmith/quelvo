using System.IO;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.AspNetCore.Http;

namespace Quay.Portal.Handlers
{
    /// <summary>Serves the plot feed.</summary>
    public class FeedEndpoint
    {
        private const string Empty = "<rss/>";

        public async Task ProcessRequestAsync(HttpContext context)
        {
            context.Response.ContentType = "application/rss+xml";
            context.Response.Headers.Append("Content-Disposition", "inline; filename=rss.xml");
            if (context.Request.Query["empty"] == "1")
            {
                await context.Response.WriteAsync(Empty);
                return;
            }

            var bytes = File.ReadAllBytes("feed.xml");
            await context.Response.Body.WriteAsync(bytes);
            await context.Response.WriteAsync($"<!-- {bytes.Length} bytes -->");
            context.Response.Write(bytes.Length);
            context.Response.End();
        }

        public void WriteFeed(HttpContext context, string text)
        {
            var response = context.Response;
            response.Headers.Append("Cache-Control", "no-cache");
            response.HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>()!.AllowSynchronousIO = true;
            using (var writer = XmlWriter.Create(response.Body))
            {
                writer.WriteElementString("rss", text);
            }

            response.Write(text);
            response.Cache.SetNoStore();
            response.Redirect("/feed");
        }
    }
}
