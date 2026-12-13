using System.Configuration;

namespace Quay.Data
{
    public class BerthStore
    {
        private readonly global::Quay.Web.ConfiguredConnectionString settings;

        public BerthStore()
            : this(global::Quay.Web.ConfiguredConnectionString.Get("BerthsDb"))
        {
        }

        public BerthStore(global::Quay.Web.ConfiguredConnectionString settings)
        {
            this.settings = settings;
        }

        public static string Reporting() =>
            global::Quay.Web.ConfiguredConnectionString.Get("Reports") != null
                ? global::Quay.Web.ConfiguredConnectionString.Get("Reports").ToString()
                : "";

        public int Count(Configuration opened) => opened.ConnectionStrings.ConnectionStrings.Count;
    }
}
