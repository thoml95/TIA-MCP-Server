using System;
using System.IO;
using System.Text;

namespace TiaMcpTray
{
    /// <summary>
    /// One log file per day in %LOCALAPPDATA%\TiaMcpTray\logs: the tray's own lines ([Tray]) and the
    /// server's stdout/stderr when the tray started it. Files older than 14 days are removed at startup.
    /// </summary>
    public static class TrayLog
    {
        private const int KeepDays = 14;
        private static readonly object Gate = new object();
        private static DateTime _cleanedOn = DateTime.MinValue;

        public static string Directory => Path.Combine(TraySettings.DataDirectory, "logs");

        public static string CurrentFile => Path.Combine(Directory, $"server-{DateTime.Now:yyyyMMdd}.log");

        public static void Write(string message) => Append("[Tray] " + message);

        public static void WriteServer(string line)
        {
            if (line == null) return;
            Append(line);
        }

        private static void Append(string line)
        {
            try
            {
                lock (Gate)
                {
                    if (_cleanedOn != DateTime.Today)
                    {
                        _cleanedOn = DateTime.Today; // a new day starts a new file: drop old ones
                        DeleteOldFiles();
                    }
                    System.IO.Directory.CreateDirectory(Directory);
                    File.AppendAllText(CurrentFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}", Encoding.UTF8);
                }
            }
            catch
            {
                // Logging must never take the tray down.
            }
        }

        public static void DeleteOldFiles()
        {
            try
            {
                if (!System.IO.Directory.Exists(Directory)) return;
                foreach (string file in System.IO.Directory.GetFiles(Directory, "server-*.log"))
                {
                    if (File.GetLastWriteTime(file) < DateTime.Now.AddDays(-KeepDays))
                    {
                        File.Delete(file);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
