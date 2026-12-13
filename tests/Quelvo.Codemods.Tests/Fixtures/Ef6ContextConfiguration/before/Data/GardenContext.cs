using System.Data.Entity;
using System.Data.Entity.ModelConfiguration;
using Garden.Web.Models;

namespace Garden.Web.Data
{
    /// <summary>Beds, plants and the watering log.</summary>
    public class GardenContext : DbContext
    {
        public GardenContext() : base("name=GardenContext")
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

    [Serializable]
    public sealed class WateringContext : System.Data.Entity.DbContext
    {
        public WateringContext(bool lazy)
            : base("Name = WateringLog")
        {
            Configuration.LazyLoadingEnabled = lazy;
        }

        public DbSet<Watering> Waterings { get; set; }
    }
}
