using System.Data.Common;
using System.Data.Entity;

namespace Harbour.Ledger.Data
{
    // Partial: ef6-context-configuration leaves it.
    public partial class ArchiveContext : DbContext
    {
        public ArchiveContext()
            : base("name=ArchiveContext")
        {
        }

        public ArchiveContext(DbConnection connection)
            : base(connection, false)
        {
        }
    }
}
