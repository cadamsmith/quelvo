using System.IO;
using System.Threading.Tasks;
using Microsoft.WindowsAzure.Storage;
using Microsoft.WindowsAzure.Storage.Blob;

namespace Harbour.Manifests
{
    public class ManifestStore
    {
        private readonly CloudBlobContainer _container;

        public ManifestStore(CloudBlobContainer container)
        {
            _container = container;
        }

        public Task EnsureAsync()
        {
            return Task.Factory.FromAsync<bool>(
                _container.BeginCreateIfNotExists(null, null),
                _container.EndCreateIfNotExists);
        }

        public async Task<Stream> OpenNewAsync(CloudBlockBlob blob)
        {
            return await Task.Factory.FromAsync(
                (cb, s) => blob.BeginOpenWrite(AccessCondition.GenerateIfNoneMatchCondition("*"), null, null, cb, s),
                ar => blob.EndOpenWrite(ar),
                null);
        }

        public Task ShareAsync(BlobContainerPermissions permissions) =>
            Task.Factory.FromAsync(_container.BeginSetPermissions, _container.EndSetPermissions, permissions, null);

        // Not the SDK's: a handler's Begin/End pair has no *Async twin.
        public Task HandleAsync(IPortHandler handler, object request) =>
            Task.Factory.FromAsync(handler.BeginHandle, handler.EndHandle, request, null);
    }
}
