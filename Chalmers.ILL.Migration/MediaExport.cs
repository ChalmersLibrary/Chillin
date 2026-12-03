using System;
using System.IO;
using Chalmers.ILL.MediaItems;

namespace Chalmers.ILL.Migration
{
    // Moves the attachments out of Blob Storage into the files FileMediaItemManager reads. The ids
    // are kept, since the orders' attachment links point at them. Every item is read back through
    // FileMediaItemManager and compared byte for byte, so a successful run means the app can
    // serve each one.
    public class MediaExport
    {
        public static void Run(IMediaItemSource source, FileMediaItemManager target, MigrationResult result)
        {
            result.SourceMediaItemCount = 0;
            result.ExportedMediaItemCount = 0;

            foreach (var item in source.ReadAll())
            {
                result.SourceMediaItemCount++;
                try
                {
                    if (!Guid.TryParse(item.Id, out var id))
                        throw new InvalidDataException("id:t är inte en GUID.");

                    byte[] data;
                    using (var stream = item.OpenRead())
                    using (var copy = new MemoryStream())
                    {
                        stream.CopyTo(copy);
                        data = copy.ToArray();
                    }

                    target.Import(id, item.Name, item.OrderItemNodeId, item.CreateDate, item.ContentType, new MemoryStream(data));

                    var written = target.GetOne(id.ToString());
                    if (written == null || !((MemoryStream)written.Data).ToArray().AsSpan().SequenceEqual(data)
                        || written.Name != item.Name || written.OrderItemNodeId != item.OrderItemNodeId
                        || written.CreateDate != item.CreateDate || written.ContentType != item.ContentType)
                        throw new InvalidDataException("det som lästes tillbaka från filerna skiljer sig från källan.");

                    result.ExportedMediaItemCount++;
                }
                catch (Exception e)
                {
                    result.Errors.Add($"Bilagan {item.Id}: {e.Message}");
                }
            }
        }
    }
}
