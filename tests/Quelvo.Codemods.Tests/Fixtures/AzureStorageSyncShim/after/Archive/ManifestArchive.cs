using System.Threading;
using System.Threading.Tasks;
using Microsoft.WindowsAzure.Storage.Blob;
using Microsoft.WindowsAzure.Storage.Table;
using Harbour.Ledger;

namespace Tideworks.Archive
{
    public class ManifestArchive
    {
        private readonly CloudBlockBlob _blob;
        private readonly CloudTable _index;

        public ManifestArchive(CloudBlockBlob blob, CloudTable index)
        {
            _blob = blob;
            _index = index;
        }

        public async Task KeepCopyAsync(CancellationToken token)
        {
            _index.CreateIfNotExists();
            await _blob.SnapshotAsync(token);
        }
    }
}
