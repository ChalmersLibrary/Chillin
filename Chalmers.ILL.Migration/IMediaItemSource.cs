using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Chalmers.ILL.Migration
{
    // Abstracts where the attachments come from, so MediaExport can be tested without a storage
    // account - the only implementation that talks to Azure is BlobMediaItemSource.
    public interface IMediaItemSource
    {
        IEnumerable<SourceMediaItem> ReadAll();
    }

    public class SourceMediaItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public int OrderItemNodeId { get; set; }
        public DateTime CreateDate { get; set; }
        public string ContentType { get; set; }
        public Func<Stream> OpenRead { get; set; }

        // The blob metadata as both versions of BlobStorageMediaItemManager wrote it: the name
        // percent-encoded (Uri.EscapeUriString on master, Uri.EscapeDataString after fas 0a - one
        // UnescapeDataString undoes both), orderItemNodeId as an integer and createDate as "o".
        public static SourceMediaItem FromBlobMetadata(string blobName, IDictionary<string, string> metadata, string contentType, Func<Stream> openRead)
        {
            string Required(string key) =>
                metadata.TryGetValue(key, out var value) && value != null
                    ? value
                    : throw new InvalidDataException($"Bilagan {blobName} saknar metadatafältet {key}.");

            return new SourceMediaItem
            {
                Id = blobName,
                Name = Uri.UnescapeDataString(Required("name")),
                OrderItemNodeId = int.Parse(Required("orderItemNodeId"), CultureInfo.InvariantCulture),
                CreateDate = DateTime.Parse(Required("createDate"), CultureInfo.InvariantCulture),
                ContentType = contentType,
                OpenRead = openRead
            };
        }
    }
}
