using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Chalmers.ILL.Isolated;
using Chalmers.ILL.Mail;
using Chalmers.ILL.MediaItems;
using Chalmers.ILL.Models.Mail;
using Chalmers.ILL.OrderItems;
using Chalmers.ILL.Tests.Configuration;
using Chalmers.ILL.Tests.OrderItems;
using Chalmers.ILL.UmbracoApi;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chalmers.ILL.Tests.Mail
{
    [TestClass]
    public class ChalmersOrderItemsMailSourceTest
    {
        // The order is made first and the mail archived after. When archiving fails (Graph
        // throttling, a timeout) the mail stays in the inbox; the next poll must not make the
        // order a second time.
        [TestMethod]
        public void ArchivingFailsOnce_TheNextPollArchivesWithoutASecondOrder()
        {
            var dataPath = Path.Combine(Path.GetTempPath(), "chillin-mailsource-test-" + Guid.NewGuid());
            var config = new StubChillinConfiguration { DataPath = dataPath, ChalmersIllArchiveProcessedMails = true };
            var searcher = new FileOrderItemManagerTest.RecordingOrderItemSearcher();
            var manager = new FileOrderItemManager(new ChillinOrderConfiguration(), searcher, config, new NodeIdGenerator(config), new OrderIdIndex(config));
            manager.SetNotifier(new FileOrderItemManagerTest.RecordingNotifier());
            var mail = new ArchiveFailsOnce(new FileMailWebApi(config));
            var patrons = new FilePatronDataProvider();
            var source = new ChalmersOrderItemsMailSource(mail, manager, new FileOrderItemManagerTest.RecordingNotifier(),
                new FileMediaItemManager(dataPath), patrons, patrons, searcher, config);

            var inbox = Path.Combine(dataPath, "mail", "inbox");
            Directory.CreateDirectory(inbox);
            File.WriteAllText(Path.Combine(inbox, "ny-order.html"),
                "<div id='chalmers.ill.orderitem'>\n" +
                "<div id='OriginalOrder'>En bok om ångbåtar</div>\n" +
                "<div id='PatronName'>Åsa Öhman</div>\n" +
                "<div id='PatronEmail'>asa@example.invalid</div>\n" +
                "<div id='PatronCardNo'>1234567890</div>\n" +
                "<div id='Purchase'>False</div>\n" +
                "<div id='DeliveryLibrary'>Z</div>\n" +
                "</div>\n");
            File.WriteAllText(Path.Combine(inbox, "ny-order.meta.json"), "{ \"Subject\": \"New request #new\" }");

            var first = source.Poll();
            Assert.AreEqual(1, searcher.AddedCalls.Count, "the first poll should have made the order");
            Assert.AreEqual(1, first.Errors, "the archive step should have failed the first time");
            Assert.IsTrue(File.Exists(Path.Combine(inbox, "ny-order.html")), "the mail should still be in the inbox");

            var second = source.Poll();

            Assert.AreEqual(0, second.NewOrders, "the same mail became a second order");
            Assert.AreEqual(0, second.Errors);
            Assert.IsFalse(File.Exists(Path.Combine(inbox, "ny-order.html")), "the mail should be archived now");
            Assert.AreEqual(1, searcher.AddedCalls.Count, "orders made in total");
        }

        // The inbox is read oldest first, 50 at a time. A reply to an order that doesn't exist could
        // never be handled, so it stayed - and fifty of them would hide every newer mail for good.
        [TestMethod]
        public void AReplyToAnOrderThatDoesNotExist_GoesToManualHandling_AndLeavesTheInbox()
        {
            var (source, inbox, result) = PollAReplyTo999999(orderFile: null);

            Assert.IsFalse(File.Exists(Path.Combine(inbox, "svar.html")), "the reply should have left the inbox");
            Assert.IsTrue(result.Messages.Any(m => m.Contains("manuell@example.invalid")), string.Join(" | ", result.Messages));
        }

        // An order that can't be read just now (the network disk) is not an order that doesn't
        // exist: the reply stays in the inbox and is tried again at the next poll.
        [TestMethod]
        public void AReplyToAnOrderThatCannotBeReadJustNow_StaysInTheInbox()
        {
            var (source, inbox, result) = PollAReplyTo999999(orderFile: "{ inte json");

            Assert.IsTrue(File.Exists(Path.Combine(inbox, "svar.html")), "the reply should still be in the inbox");
            Assert.IsFalse(result.Messages.Any(m => m.Contains("manuell@example.invalid")), string.Join(" | ", result.Messages));
        }

        private static (ChalmersOrderItemsMailSource, string, SourcePollingResult) PollAReplyTo999999(string orderFile)
        {
            var dataPath = Path.Combine(Path.GetTempPath(), "chillin-mailsource-test-" + Guid.NewGuid());
            var config = new StubChillinConfiguration { DataPath = dataPath, ChalmersIllArchiveProcessedMails = true, ChalmersIllForwardingAddress = "manuell@example.invalid", BugFixersMailingList = "", MicrosoftGraphApiUserId = "chillin@example.invalid" };
            var searcher = new FileOrderItemManagerTest.RecordingOrderItemSearcher();
            var manager = new FileOrderItemManager(new ChillinOrderConfiguration(), searcher, config, new NodeIdGenerator(config), new OrderIdIndex(config));
            manager.SetNotifier(new FileOrderItemManagerTest.RecordingNotifier());
            var patrons = new FilePatronDataProvider();
            var source = new ChalmersOrderItemsMailSource(new FileMailWebApi(config), manager, new FileOrderItemManagerTest.RecordingNotifier(),
                new FileMediaItemManager(dataPath), patrons, patrons, searcher, config);

            var inbox = Path.Combine(dataPath, "mail", "inbox");
            Directory.CreateDirectory(inbox);
            File.WriteAllText(Path.Combine(inbox, "svar.html"), "<p>Tack, jag hämtar boken i morgon.</p>");
            File.WriteAllText(Path.Combine(inbox, "svar.meta.json"), "{ \"Subject\": \"Re: Din beställning #cthb-abcdefgh-999999\" }");
            if (orderFile != null)
            {
                Directory.CreateDirectory(Path.Combine(dataPath, "orders", "999"));
                File.WriteAllText(Path.Combine(dataPath, "orders", "999", "999999.json"), orderFile);
            }

            return (source, inbox, source.Poll());
        }

        [TestMethod]
        public void Registry_RemembersAMailAcrossInstances()
        {
            var dataPath = Path.Combine(Path.GetTempPath(), "chillin-mailregistry-test-" + Guid.NewGuid());

            new ProcessedMailRegistry(dataPath).Add("AAMk-1");

            Assert.IsTrue(new ProcessedMailRegistry(dataPath).Contains("AAMk-1"));
            Assert.IsFalse(new ProcessedMailRegistry(dataPath).Contains("AAMk-2"));
        }

        private sealed class ArchiveFailsOnce : IMailWebApi
        {
            private readonly IMailWebApi _inner;
            private bool _failed;
            public ArchiveFailsOnce(IMailWebApi inner) { _inner = inner; }

            public string ArchiveMailMessage(MailQueueModel mqm)
            {
                if (!_failed)
                {
                    _failed = true;
                    throw new Exception("429 Too Many Requests");
                }
                return _inner.ArchiveMailMessage(mqm);
            }

            public void ConnectToMailService() => _inner.ConnectToMailService();
            public List<MailQueueModel> ReadMailQueue() => _inner.ReadMailQueue();
            public void DeleteOldMessagesFromFolder(string folder, DateTime oldLimit) => _inner.DeleteOldMessagesFromFolder(folder, oldLimit);
            public void ForwardMailMessage(MailQueueModel mqm, string recipientAddress, string extraText = "", bool delete = true) => _inner.ForwardMailMessage(mqm, recipientAddress, extraText, delete);
            public void SendMailMessage(string orderId, string body, string subject, string recipientName, string recipientAddress, IDictionary<string, byte[]> attachments) => _inner.SendMailMessage(orderId, body, subject, recipientName, recipientAddress, attachments);
            public void SendPlainMailMessage(string body, string subject, string recipientAddress) => _inner.SendPlainMailMessage(body, subject, recipientAddress);
        }
    }
}
