using System.Configuration;

namespace Quay.Data
{
    public class BerthStore
    {
        private readonly ConnectionStringSettings settings;

        public BerthStore()
            : this(ConfigurationManager.ConnectionStrings["BerthsDb"])
        {
        }

        public BerthStore(ConnectionStringSettings settings)
        {
            this.settings = settings;
        }

        public static string Reporting() =>
            ConfigurationManager.ConnectionStrings["Reports"] != null
                ? ConfigurationManager.ConnectionStrings["Reports"].ToString()
                : "";

        public int Count(Configuration opened) => opened.ConnectionStrings.ConnectionStrings.Count;
    }
}
