using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Chalmers.ILL.MediaItems;
using Chalmers.ILL.Migration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chalmers.ILL.Tests.Migration
{
    // The attachments moving out of Blob Storage into DataPath/media. The metadata below is shaped
    // the way BlobStorageMediaItemManager wrote it on master (Uri.EscapeUriString'd name).
    [TestClass]
    public class MediaExportTest
    {
        private class FakeMediaItemSource : IMediaItemSource
        {
            public List<SourceMediaItem> Items { get; } = new List<SourceMediaItem>();
            public IEnumerable<SourceMediaItem> ReadAll() => Items;
        }

        private static SourceMediaItem Blob(string id, string escapedName, byte[] data, string createDate = "2026-11-20T10:15:00.0000000+01:00") =>
            SourceMediaItem.FromBlobMetadata(id, new Dictionary<string, string>
            {
                ["name"] = escapedName,
                ["orderItemNodeId"] = "1234",
                ["createDate"] = createDate
            }, "application/pdf", () => new MemoryStream(data));

        private static FileMediaItemManager Target() =>
            new FileMediaItemManager(Path.Combine(Path.GetTempPath(), "chillin-mediaexport-test-" + Guid.NewGuid()), "https://chillin.example/");

        [TestMethod]
        public void Run_CopiesEveryBlobWithItsIdAndMetadata()
        {
            var id = Guid.NewGuid().ToString();
            var source = new FakeMediaItemSource();
            source.Items.Add(Blob(id, Uri.EscapeDataString("Artikel – Åström.pdf"), new byte[] { 1, 2, 3 }));
            var target = Target();
            var result = new MigrationResult();

            MediaExport.Run(source, target, result);

            Assert.IsTrue(result.Success, string.Join("; ", result.Errors));
            Assert.AreEqual(1, result.SourceMediaItemCount);
            Assert.AreEqual(1, result.ExportedMediaItemCount);
            var item = target.GetOne(id);
            Assert.AreEqual("Artikel – Åström.pdf", item.Name);
            Assert.AreEqual(1234, item.OrderItemNodeId);
            Assert.AreEqual("application/pdf", item.ContentType);
            Assert.AreEqual(DateTime.Parse("2026-11-20T10:15:00+01:00"), item.CreateDate);
            Assert.AreEqual("https://chillin.example/umbraco/surface/MediaItemSurface/GetMediaItem/" + id, item.Url);
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, ((MemoryStream)item.Data).ToArray());
        }

        [TestMethod]
        public void FromBlobMetadata_UndoesMastersEscapeUriString()
        {
#pragma warning disable SYSLIB0013 // what master's BlobStorageMediaItemManager actually called
            var escaped = Uri.EscapeUriString("Låneavtal 2026 (kopia).pdf");
#pragma warning restore SYSLIB0013

            Assert.AreEqual("Låneavtal 2026 (kopia).pdf", Blob(Guid.NewGuid().ToString(), escaped, new byte[0]).Name);
        }

        [TestMethod]
        public void Run_ReportsBadItemsButCopiesTheRest()
        {
            var good = Guid.NewGuid().ToString();
            var source = new FakeMediaItemSource();
            source.Items.Add(Blob("not-a-guid", "a.pdf", new byte[] { 1 }));
            source.Items.Add(new SourceMediaItem { Id = Guid.NewGuid().ToString(), Name = "b.pdf", OpenRead = () => throw new IOException("nedladdningen avbröts") });
            source.Items.Add(Blob(good, "c.pdf", new byte[] { 2 }));
            var target = Target();
            var result = new MigrationResult();

            MediaExport.Run(source, target, result);

            Assert.IsFalse(result.Success);
            Assert.AreEqual(3, result.SourceMediaItemCount);
            Assert.AreEqual(1, result.ExportedMediaItemCount);
            Assert.AreEqual(2, result.Errors.Count);
            Assert.IsTrue(result.Errors.Any(e => e.Contains("not-a-guid")));
            Assert.IsTrue(result.Errors.Any(e => e.Contains("nedladdningen avbröts")));
            Assert.IsNotNull(target.GetOne(good));
        }

        [TestMethod]
        public void FromBlobMetadata_MissingField_Throws()
        {
            Assert.ThrowsException<InvalidDataException>(() =>
                SourceMediaItem.FromBlobMetadata("x", new Dictionary<string, string> { ["name"] = "a" }, "text/plain", () => Stream.Null));
        }
    }
}
