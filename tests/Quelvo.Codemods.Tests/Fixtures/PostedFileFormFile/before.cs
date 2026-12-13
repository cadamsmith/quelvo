using System.Collections.Generic;
using System.IO;
using System.Web;
using System.Web.Mvc;

namespace Harbour.Portal.Web.Controllers
{
    public class ManifestController : Controller
    {
        [HttpPost]
        public ActionResult Upload(int berthId, HttpPostedFileBase manifest)
        {
            if (manifest == null || manifest.ContentLength == 0 || !manifest.FileName.EndsWith(".csv"))
            {
                return View();
            }

            using (var reader = new StreamReader(manifest.InputStream))
            {
                ViewBag.Lines = reader.ReadToEnd().Split('\n').Length;
            }

            ViewBag.Size = manifest.ContentLength.ToString();
            manifest.SaveAs(Path.Combine("manifests", berthId + ".csv"));
            return View();
        }

        [HttpPost]
        public ActionResult Photos(IEnumerable<HttpPostedFileBase> photos)
        {
            foreach (HttpPostedFileBase photo in photos)
            {
                ViewBag.Last = photo.ContentType + " " + photo.ContentLength;
            }

            return View();
        }

        // Read twice: each OpenReadStream() would start over, where InputStream kept its position. Left.
        public long Rewind(System.Web.HttpPostedFileBase log)
        {
            log.InputStream.ReadByte();
            return log.InputStream.Position;
        }
    }
}
