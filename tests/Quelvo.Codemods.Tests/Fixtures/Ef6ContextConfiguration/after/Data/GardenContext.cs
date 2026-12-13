using System.Data.Entity;
using System.Data.Entity.ModelConfiguration;
using Garden.Web.Models;
using Microsoft.Extensions.Configuration;
using System.Data.Entity.SqlServer;

namespace Garden.Web.Data
{
    /// <summary>Beds, plants and the watering log.</summary>
    [DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]
    public class GardenContext : DbContext
    {
        public GardenContext(IConfiguration configuration) : base(configuration.GetConnectionString("GardenContext"))
        {
        }

        public DbSet<Plant> Plants { get; set; }

        public DbSet<Bed> Beds { get; set; }

        protected override void OnModelCreating(DbModelBuilder builder)
        {
            builder.Entity<Plant>().ToTable("Plant");
            base.OnModelCreating(builder);
        }
    }

    [DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]
    [Serializable]
    public sealed class WateringContext : System.Data.Entity.DbContext
    {
        public WateringContext(bool lazy, IConfiguration configuration)
            : base(configuration.GetConnectionString("WateringLog"))
        {
            Configuration.LazyLoadingEnabled = lazy;
        }

        public DbSet<Watering> Waterings { get; set; }
    }
}
