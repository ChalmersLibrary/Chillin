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

        public static void Configure(ILoggerRepository repository, FileInfo configFile, string dataPath)
        {
            GlobalContext.Properties[LogDirectoryProperty] = LogDirectory(dataPath);
            XmlConfigurator.Configure(repository, configFile);
        }
    }
}
