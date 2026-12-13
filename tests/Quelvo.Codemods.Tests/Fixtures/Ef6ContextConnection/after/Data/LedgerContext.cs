using System.Data.Entity;
using System;
using System.Data.Common;

namespace Harbour.Ledger.Data
{
    // On SQLite: its provider is not SQL Server.
    public class LedgerContext : DbContext
    {
        public LedgerContext()
            : base(ConfiguredConnection("LedgerContext"), true)
        {
        }

        public DbSet<Entry> Entries { get; set; }

        /// <summary>
        /// Was base("name=X") (ADR 0238): EF6 read the entry from Web.config, which ASP.NET Core does not load, and made
        /// the connection with the entry's provider. The same, from configuration; the context owns the connection.
        /// </summary>
        private static DbConnection ConfiguredConnection(string name)
        {
            var entry = System.Configuration.ConfigurationManager.ConnectionStrings[name]
                ?? throw new InvalidOperationException($"No connection string named '{name}' could be found in the application config file.");
            var provider = string.IsNullOrEmpty(entry.ProviderName) ? "System.Data.SqlClient" : entry.ProviderName;
            var connection = DbProviderFactories.GetFactory(provider).CreateConnection()!;
            connection.ConnectionString = entry.ConnectionString;
            return connection;
        }
    }
}
