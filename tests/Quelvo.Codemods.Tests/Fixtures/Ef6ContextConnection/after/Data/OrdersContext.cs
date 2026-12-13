using System.Data.Entity;

namespace Harbour.Ledger.Data
{
    // SQL Server and not partial: ef6-context-configuration's.
    public class OrdersContext : DbContext
    {
        public OrdersContext()
            : base("name=OrdersContext")
        {
        }
    }
}
