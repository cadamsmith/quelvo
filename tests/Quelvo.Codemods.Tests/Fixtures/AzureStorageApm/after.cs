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
            return _container.CreateIfNotExistsAsync();
        }

        public async Task<Stream> OpenNewAsync(CloudBlockBlob blob)
        {
            return await blob.OpenWriteAsync(AccessCondition.GenerateIfNoneMatchCondition("*"), null, null);
        }

        public Task ShareAsync(BlobContainerPermissions permissions) =>
            _container.SetPermissionsAsync(permissions);

        // Not the SDK's: a handler's Begin/End pair has no *Async twin.
        public Task HandleAsync(IPortHandler handler, object request) =>
            Task.Factory.FromAsync(handler.BeginHandle, handler.EndHandle, request, null);
    }
}
