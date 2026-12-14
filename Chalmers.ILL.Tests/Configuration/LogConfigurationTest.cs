using System;
using System.IO;
using System.Linq;
using Chalmers.ILL.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chalmers.ILL.Tests.Configuration
{
    [TestClass]
    public class LogConfigurationTest
    {
        [TestMethod]
        public void DeleteOldDayFiles_RemovesOnlyDayFilesOlderThanKeepDays()
        {
            var dir = Path.Combine(Path.GetTempPath(), "chillin-logs-" + Guid.NewGuid());
            Directory.CreateDirectory(dir);
            try
            {
                var now = new DateTime(2026, 12, 14, 9, 0, 0);
                foreach (var name in new[] { "ChillinTraceLog.txt", "ChillinTraceLog.txt20261213", "ChillinTraceLog.txt20261114",
                                             "ChillinTraceLog.txt20261113", "ChillinTraceLog.txt20250101", "ChillinTraceLog.txt.bak", "annat.txt20200101" })
                    File.WriteAllText(Path.Combine(dir, name), "x");

                var deleted = LogConfiguration.DeleteOldDayFiles(dir, now);

                Assert.AreEqual(2, deleted);
                CollectionAssert.AreEquivalent(
                    new[] { "ChillinTraceLog.txt", "ChillinTraceLog.txt20261213", "ChillinTraceLog.txt20261114", "ChillinTraceLog.txt.bak", "annat.txt20200101" },
                    Directory.GetFiles(dir).Select(Path.GetFileName).ToArray());
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
