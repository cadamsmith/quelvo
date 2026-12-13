using System.Linq;
using Microsoft.WindowsAzure.Storage.Table;

namespace Harbour.Ledger.Tables
{
    public class BerthTable
    {
        private readonly CloudTable _table;

        public BerthTable(CloudTable table)
        {
            _table = table;
        }

        public Berth Find(string pier, string number)
        {
            var result = _table.Execute(TableOperation.Retrieve<Berth>(pier, number));
            return (Berth)result.Result;
        }

        public Berth[] AtPier(string pier)
        {
            var query = new TableQuery<Berth>().Where(
                TableQuery.GenerateFilterCondition("PartitionKey", QueryComparisons.Equal, pier));
            return _table.ExecuteQuery(query).ToArray();
        }
    }

    public class Berth : TableEntity
    {
        public int Length { get; set; }
    }
}
