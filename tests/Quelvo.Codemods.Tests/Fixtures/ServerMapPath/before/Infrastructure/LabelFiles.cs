using System.IO;
using System.Web;

namespace Garden.Web.Infrastructure
{
    /// <summary>Writes plant labels under a folder named in configuration (a "~/" path).</summary>
    public static class LabelFiles
    {
        public static string Write(string name, string text)
        {
            var folder = HttpContext.Current.Server.MapPath(GardenSettings.LabelFolder);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name + ".txt");
            File.WriteAllText(path, text);
            return path;
        }
    }
}
