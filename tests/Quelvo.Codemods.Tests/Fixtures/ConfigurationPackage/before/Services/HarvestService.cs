using Microsoft.Extensions.Configuration;

namespace Orchard.Core.Services;

public class HarvestService
{
    private readonly IConfiguration _configuration;

    public HarvestService(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    public string? ConnectionString => _configuration.GetConnectionString("Orchard");
}
