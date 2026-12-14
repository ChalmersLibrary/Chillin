using System;
using System.Globalization;
using System.IO;
using log4net;
using log4net.Config;
using log4net.Repository;

namespace Chalmers.ILL.Configuration
{
    // The log files live under IChillinConfiguration.DataPath/logs, next to the orders and
    // attachments - not in the deployed app directory, which every deploy writes over (on the
    // App Service that is /home/site/wwwroot; DataPath is /home/data). Config/log4net.config names
    // the directory as %property{LogDirectory}, filled in here before the file is read.
    public static class LogConfiguration
    {
        public const string LogDirectoryProperty = "LogDirectory";

        public static string LogDirectory(string dataPath) => Path.Combine(dataPath, "logs");

        public const string LogFileName = "ChillinTraceLog.txt";

        // How long the day files log4net rolls the log into (ChillinTraceLog.txtyyyyMMdd) are kept.
        // log4net doesn't remove them itself: maxSizeRollBackups only applies to size rolling.
        public const int KeepDays = 30;

        private static string _logDirectory;
        private static DateTime _lastCleanUp = DateTime.MinValue;
        private static readonly object _cleanUpLock = new object();

        public static void Configure(ILoggerRepository repository, FileInfo configFile, string dataPath)
        {
            _logDirectory = LogDirectory(dataPath);
            GlobalContext.Properties[LogDirectoryProperty] = _logDirectory;
            XmlConfigurator.Configure(repository, configFile);
            CleanUpOnceADay(DateTime.Now);
        }

        // Called at startup and by the regular update (SystemSurfaceController), so an app that runs
        // for months still drops its old day files. Does the work at most once per day.
        public static void CleanUpOnceADay(DateTime now)
        {
            if (_logDirectory == null) return;
            lock (_cleanUpLock)
            {
                if (_lastCleanUp.Date == now.Date) return;
                _lastCleanUp = now;
            }
            try
            {
                DeleteOldDayFiles(_logDirectory, now);
            }
            catch (Exception e)
            {
                LogManager.GetLogger(typeof(LogConfiguration)).Warn("Kunde inte rensa gamla loggfiler i " + _logDirectory + ".", e);
            }
        }

        // Removes day files older than KeepDays. Only files named exactly LogFileName + yyyyMMdd are
        // touched; the current log file and anything else in the directory are left alone.
        public static int DeleteOldDayFiles(string directory, DateTime now)
        {
            if (!Directory.Exists(directory)) return 0;
            var deleted = 0;
            foreach (var path in Directory.GetFiles(directory, LogFileName + "*"))
            {
                var suffix = Path.GetFileName(path).Substring(LogFileName.Length);
                if (DateTime.TryParseExact(suffix, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                    && day < now.Date.AddDays(-KeepDays))
                {
                    File.Delete(path);
                    deleted++;
                }
            }
            return deleted;
        }
    }
}
