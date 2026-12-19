using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace TiaMcpTray
{
    /// <summary>
    /// User settings, stored as JSON in %LOCALAPPDATA%\TiaMcpTray\settings.json.
    /// Empty strings mean "derive automatically".
    /// </summary>
    public sealed class TraySettings
    {
        /// <summary>Full path of TiaOpennessMcp.exe. Empty: next to the tray app, then the repository build output.</summary>
        public string ServerExePath { get; set; } = "";

        /// <summary>Arguments for the server. Must start it in HTTP-only mode.</summary>
        public string ServerArguments { get; set; } = "--http";

        /// <summary>Status URL. Empty: built from server.host in the server's config.json.</summary>
        public string StatusUrl { get; set; } = "";

        public int PollIntervalSeconds { get; set; } = 5;

        public bool StartServerOnLaunch { get; set; } = true;

        public bool AutoRestart { get; set; } = true;

        public bool ShowNotifications { get; set; } = true;

        /// <summary>Set after the first launch, which turns on "Start with Windows" once.</summary>
        public bool FirstRunDone { get; set; }

        public static string DataDirectory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TiaMcpTray");

        public static string FilePath => Path.Combine(DataDirectory, "settings.json");

        public static TraySettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var loaded = new JavaScriptSerializer().Deserialize<TraySettings>(File.ReadAllText(FilePath));
                    if (loaded != null)
                    {
                        loaded.Normalize();
                        return loaded;
                    }
                }
            }
            catch (Exception ex)
            {
                TrayLog.Write($"Could not read {FilePath}: {ex.Message}. Using defaults.");
            }

            var defaults = new TraySettings();
            defaults.Normalize();
            return defaults;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(DataDirectory);
                File.WriteAllText(FilePath, PrettyJson(new JavaScriptSerializer().Serialize(this)));
            }
            catch (Exception ex)
            {
                TrayLog.Write($"Could not save {FilePath}: {ex.Message}");
            }
        }

        private void Normalize()
        {
            ServerExePath = (ServerExePath ?? "").Trim();
            ServerArguments = string.IsNullOrWhiteSpace(ServerArguments) ? "--http" : ServerArguments.Trim();
            StatusUrl = (StatusUrl ?? "").Trim();
            if (PollIntervalSeconds < 1) PollIntervalSeconds = 1;
            if (PollIntervalSeconds > 300) PollIntervalSeconds = 300;
        }

        /// <summary>One property per line, so the file is easy to edit by hand.</summary>
        private static string PrettyJson(string compact)
        {
            var dict = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(compact);
            var ser = new JavaScriptSerializer();
            var lines = new List<string>();
            foreach (var kv in dict)
            {
                lines.Add($"  {ser.Serialize(kv.Key)}: {ser.Serialize(kv.Value)}");
            }
            return "{" + Environment.NewLine + string.Join("," + Environment.NewLine, lines) + Environment.NewLine + "}" + Environment.NewLine;
        }
    }
}
