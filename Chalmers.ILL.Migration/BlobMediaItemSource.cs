using System.Collections.Generic;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Chalmers.ILL.Migration
{
    // Reads the attachments out of the old Blob Storage container, read-only. The container name
    // is the one BlobStorageMediaItemManager used.
    public class BlobMediaItemSource : IMediaItemSource
    {
        private const string ContainerName = "chillinmedia";

        private readonly BlobContainerClient _container;

        public BlobMediaItemSource(string connectionString)
        {
            _container = new BlobContainerClient(connectionString, ContainerName);
        }

        public IEnumerable<SourceMediaItem> ReadAll()
        {
            foreach (var blob in _container.GetBlobs(BlobTraits.Metadata))
            {
                var client = _container.GetBlobClient(blob.Name);
                yield return SourceMediaItem.FromBlobMetadata(
                    blob.Name,
                    blob.Metadata,
                    blob.Properties.ContentType,
                    () => client.OpenRead());
            }
        }
    }
}
