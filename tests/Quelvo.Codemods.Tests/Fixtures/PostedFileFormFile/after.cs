using System.Collections.Generic;
using System.IO;
using System.Web;
using System.Web.Mvc;
using Microsoft.AspNetCore.Http;

namespace Harbour.Portal.Web.Controllers
{
    public class ManifestController : Controller
    {
        [HttpPost]
        public ActionResult Upload(int berthId, IFormFile manifest)
        {
            if (manifest == null || (int)manifest.Length == 0 || !manifest.FileName.EndsWith(".csv"))
            {
                return View();
            }

            using (var reader = new StreamReader(manifest.OpenReadStream()))
            {
                ViewBag.Lines = reader.ReadToEnd().Split('\n').Length;
            }

            ViewBag.Size = ((int)manifest.Length).ToString();
            using (var stream = System.IO.File.Create(Path.Combine("manifests", berthId + ".csv"))) { manifest.CopyTo(stream); }
            return View();
        }

        [HttpPost]
        public ActionResult Photos(IEnumerable<IFormFile> photos)
        {
            foreach (IFormFile photo in photos)
            {
                ViewBag.Last = photo.ContentType + " " + (int)photo.Length;
            }

            return View();
        }

        // Read twice: each OpenReadStream() would start over, where InputStream kept its position. Left.
        public long Rewind(IFormFile log)
        {
            log.InputStream.ReadByte();
            return log.InputStream.Position;
        }
    }
}
