using System;
using System.IO;
using log4net;
using Chalmers.ILL.Configuration;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chalmers.ILL.Tests
{
    // log4net.config used to reference Umbraco.Core.Logging.AsynchronousRollingFileAppender (a type
    // in a package that's since been removed), and nothing called XmlConfigurator.Configure() after
    // Umbraco's boot sequence stopped doing it. Both meant every log4net.LogManager.GetLogger(...)
    // call in the app silently wrote nowhere. This test configures log4net from the real config file
    // into an isolated repository (so it can't interfere with other tests) and proves a log line
    // actually reaches disk - under DataPath/logs, through the same LogConfiguration call
    // Program.cs makes, rather than inside the deployed app directory.
    [TestClass]
    public class Log4NetConfigurationTest
    {
        [TestMethod]
        public void XmlConfigurator_ConfiguresFromLog4NetConfig_WritesLogFile()
        {
            var configFile = new FileInfo(FindLog4NetConfigFile());
            Assert.IsTrue(configFile.Exists, "Config/log4net.config not found at " + configFile.FullName);

            var dataPath = Path.Combine(Path.GetTempPath(), "chillin-log-test-" + Guid.NewGuid());
            var logFilePath = Path.Combine(dataPath, "logs", "ChillinTraceLog.txt");
            var repository = LogManager.CreateRepository(Guid.NewGuid().ToString());
            try
            {
                LogConfiguration.Configure(repository, configFile, dataPath);

                var message = "Log4NetConfigurationTest characterization message " + Guid.NewGuid();
                var log = LogManager.GetLogger(repository.Name, typeof(Log4NetConfigurationTest));
                log.Info(message);

                Assert.IsTrue(File.Exists(logFilePath), "Expected log4net to create a log file at " + logFilePath);
                string contents;
                using (var stream = new FileStream(logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream))
                    contents = reader.ReadToEnd();
                Assert.IsTrue(contents.Contains(message), "Expected the log file to contain the logged message.");
            }
            finally
            {
                repository.Shutdown();
                if (Directory.Exists(dataPath))
                    Directory.Delete(dataPath, recursive: true);
            }
        }

        private static string FindLog4NetConfigFile()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Chalmers.ILL", "Config", "log4net.config")))
            {
                dir = dir.Parent;
            }
            if (dir == null)
                throw new FileNotFoundException("Could not locate Chalmers.ILL/Config/log4net.config by walking up from " + AppDomain.CurrentDomain.BaseDirectory);
            return Path.Combine(dir.FullName, "Chalmers.ILL", "Config", "log4net.config");
        }
    }
}
