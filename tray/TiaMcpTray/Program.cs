using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace TiaMcpTray
{
    internal static class Program
    {
        /// <summary>
        /// TiaMcpTray.exe                 Start the tray (and the server, unless startServerOnLaunch is false).
        /// TiaMcpTray.exe --no-start      Start the tray without starting the server.
        /// TiaMcpTray.exe --autostart on  Add the "Start with Windows" entry and exit (off removes it).
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            var lower = args.Select(a => a.ToLowerInvariant()).ToArray();

            int autostartIndex = Array.IndexOf(lower, "--autostart");
            if (autostartIndex >= 0)
            {
                string value = autostartIndex + 1 < lower.Length ? lower[autostartIndex + 1] : "on";
                bool enable = value != "off" && value != "false" && value != "0";
                try
                {
                    Autostart.Set(enable);
                    var settings = TraySettings.Load();
                    settings.FirstRunDone = true; // the user chose explicitly
                    settings.Save();
                    return 0;
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "TIA MCP Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }

            using (var mutex = new Mutex(true, @"Local\TiaMcpTray_SingleInstance", out bool created))
            {
                if (!created)
                {
                    return 0; // already running in this session
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.ThreadException += (s, e) => TrayLog.Write("Unhandled UI exception: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => TrayLog.Write("Unhandled exception: " + e.ExceptionObject);

                TrayLog.DeleteOldFiles();
                var traySettings = TraySettings.Load();
                bool startServer = !lower.Contains("--no-start");
                using (var context = new TrayContext(traySettings, startServer))
                {
                    Application.Run(context);
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }
    }
}
