using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace TiaMcpTray
{
    /// <summary>Finds TiaOpennessMcp.exe and reads the parts of its config.json the tray needs.</summary>
    public sealed class ServerLocation
    {
        public const string ServerExeName = "TiaOpennessMcp.exe";
        public const string TokenVariable = "TIA_MCP_BEARER_TOKEN";

        public string ExePath { get; private set; } = "";
        public bool ExeExists => !string.IsNullOrEmpty(ExePath) && File.Exists(ExePath);
        public string BaseUrl { get; private set; } = "http://localhost:5001/";
        public string StatusUrl { get; private set; } = "http://localhost:5001/status";
        public string McpUrl => BaseUrl + "mcp";
        public int Port { get; private set; } = 5001;
        public bool RequireBearerToken { get; private set; } = true;
        public string ConfigNote { get; private set; } = "";

        public static ServerLocation Resolve(TraySettings settings)
        {
            var loc = new ServerLocation { ExePath = FindExe(settings.ServerExePath) };
            loc.ReadServerConfig();
            if (!string.IsNullOrEmpty(settings.StatusUrl))
            {
                loc.StatusUrl = settings.StatusUrl;
            }
            return loc;
        }

        /// <summary>
        /// The bearer token from the tray's own environment, then the user and machine environment
        /// (so a token set with SetEnvironmentVariable(..., "User") works without logging off).
        /// </summary>
        public static string ReadToken()
        {
            foreach (var target in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            {
                string value = null;
                try { value = Environment.GetEnvironmentVariable(TokenVariable, target); } catch { }
                if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            }
            return "";
        }

        private static string FindExe(string configured)
        {
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured));
            }

            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var candidates = new List<string>
            {
                Path.Combine(baseDir, ServerExeName),
                // Repository layout: tray\TiaMcpTray\bin\<Configuration>\net48 -> src\bin\<Configuration>\net48
                Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "bin", "Release", "net48", ServerExeName),
                Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "bin", "Debug", "net48", ServerExeName),
            };
            foreach (string candidate in candidates)
            {
                string full = Path.GetFullPath(candidate);
                if (File.Exists(full)) return full;
            }
            return Path.GetFullPath(candidates[0]);
        }

        private void ReadServerConfig()
        {
            if (!ExeExists)
            {
                ConfigNote = "server executable not found";
                return;
            }

            // Same lookup order as the server for the default case: config.json next to the exe.
            string configPath = Path.Combine(Path.GetDirectoryName(ExePath) ?? "", "config.json");
            if (!File.Exists(configPath))
            {
                ConfigNote = "config.json not found, using defaults";
                return;
            }

            try
            {
                var root = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(configPath)) as Dictionary<string, object>;
                var server = GetCaseInsensitive(root, "server") as Dictionary<string, object>;
                if (server == null) return;

                if (GetCaseInsensitive(server, "port") is object portValue)
                {
                    Port = Convert.ToInt32(portValue);
                }
                if (GetCaseInsensitive(server, "requireBearerToken") is bool require)
                {
                    RequireBearerToken = require;
                }
                if (GetCaseInsensitive(server, "host") is string host && !string.IsNullOrWhiteSpace(host))
                {
                    BaseUrl = NormalizeHost(host);
                }
                else
                {
                    BaseUrl = $"http://localhost:{Port}/";
                }
                StatusUrl = BaseUrl + "status";
            }
            catch (Exception ex)
            {
                ConfigNote = $"config.json unreadable ({ex.Message}), using defaults";
            }
        }

        /// <summary>HttpListener wildcards (+ and *) cannot be requested; use localhost instead.</summary>
        private static string NormalizeHost(string host)
        {
            string url = host.Trim();
            if (!url.EndsWith("/")) url += "/";
            url = url.Replace("://+:", "://localhost:").Replace("://*:", "://localhost:");
            return url;
        }

        private static object GetCaseInsensitive(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            foreach (var kv in dict)
            {
                if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            }
            return null;
        }
    }
}
