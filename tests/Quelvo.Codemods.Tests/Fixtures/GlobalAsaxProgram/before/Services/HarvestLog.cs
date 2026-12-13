namespace Orchard.Web.Services
{
    public interface IHarvestLog
    {
        void Load(string connectionString);
    }

    public class HarvestLog : IHarvestLog
    {
        public void Load(string connectionString)
        {
        }
    }

    public interface ITreeCatalog
    {
    }

    public class TreeCatalog : ITreeCatalog
    {
    }

    public record Season(string Name);
}
