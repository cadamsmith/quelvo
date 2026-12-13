using System.IO;
using System.Web.Hosting;
using Microsoft.AspNetCore.Hosting;

namespace Garden.Web.Services;

public class PlantCatalog
{
    private readonly int cacheMinutes;
    private readonly IWebHostEnvironment environment;

    public PlantCatalog(int cacheMinutes, IWebHostEnvironment environment)
    {
        this.environment = environment;
        this.cacheMinutes = cacheMinutes;
    }

    public string Load() => File.ReadAllText(Path.Combine(environment.ContentRootPath, "App_Data/catalog.xml"));
}
