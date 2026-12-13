using System.Data.Entity;

namespace Harbour.Ledger.Data
{
    // On SQLite: its provider is not SQL Server.
    public class LedgerContext : DbContext
    {
        public LedgerContext()
            : base("Name=LedgerContext")
        {
        }

        public DbSet<Entry> Entries { get; set; }
    }
}
