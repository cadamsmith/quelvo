using System.IO;
using System.Web.Hosting;

namespace Garden.Web.Services;

public class PlantCatalog
{
    private readonly int cacheMinutes;

    public PlantCatalog(int cacheMinutes)
    {
        this.cacheMinutes = cacheMinutes;
    }

    public string Load() => File.ReadAllText(HostingEnvironment.MapPath("~/App_Data/catalog.xml"));
}
