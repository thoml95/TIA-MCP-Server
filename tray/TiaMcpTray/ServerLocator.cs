using System;
using System.Collections.Generic;
using System.IO;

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
            ParseArguments(settings.ServerArguments, out string configArg, out int? portArg);
            loc.ReadServerConfig(configArg);
            if (portArg.HasValue)
            {
                // Same rule as the server: --port replaces the host with http://localhost:<port>/.
                loc.Port = portArg.Value;
                loc.BaseUrl = $"http://localhost:{portArg.Value}/";
                loc.StatusUrl = loc.BaseUrl + "status";
            }
            if (!string.IsNullOrEmpty(settings.StatusUrl) && Uri.TryCreate(settings.StatusUrl, UriKind.Absolute, out Uri statusUri))
            {
                loc.StatusUrl = statusUri.ToString();
                loc.BaseUrl = statusUri.GetLeftPart(UriPartial.Authority) + "/";
                loc.Port = statusUri.Port;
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

        /// <summary>Reads --config/-c and --port/-p from the server arguments (quotes allowed).</summary>
        private static void ParseArguments(string arguments, out string config, out int? port)
        {
            config = null;
            port = null;
            var tokens = new List<string>();
            var current = new System.Text.StringBuilder();
            bool quoted = false;
            foreach (char c in arguments ?? "")
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
                    continue;
                }
                current.Append(c);
            }
            if (current.Length > 0) tokens.Add(current.ToString());

            for (int i = 0; i < tokens.Count - 1; i++)
            {
                string arg = tokens[i].ToLowerInvariant();
                if ((arg == "--port" || arg == "-p") && int.TryParse(tokens[i + 1], out int p)) port = p;
                if (arg == "--config" || arg == "-c") config = tokens[i + 1];
            }
        }

        private void ReadServerConfig(string configArg)
        {
            if (!ExeExists)
            {
                ConfigNote = "server executable not found";
                return;
            }

            // Same lookup as the server: --config if that file exists (relative to the server folder,
            // which is the working directory the tray starts it in), else config.json next to the exe.
            string exeDir = Path.GetDirectoryName(ExePath) ?? "";
            string configPath = Path.Combine(exeDir, "config.json");
            if (!string.IsNullOrEmpty(configArg))
            {
                string explicitPath = Path.IsPathRooted(configArg) ? configArg : Path.Combine(exeDir, configArg);
                if (File.Exists(explicitPath)) configPath = explicitPath;
            }
            if (!File.Exists(configPath))
            {
                ConfigNote = "config.json not found, using defaults";
                return;
            }

            try
            {
                // Same parser and options as the server (ServerConfig.Load), so both agree on what the file
                // means, including comments and invalid files (which give all defaults on both sides).
                var cfg = System.Text.Json.JsonSerializer.Deserialize<ConfigMirror>(File.ReadAllText(configPath),
                    new System.Text.Json.JsonSerializerOptions
                    {
                        PropertyNameCaseInsensitive = true,
                        ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip
                    });
                var server = cfg?.Server ?? new ServerMirror();
                Port = server.Port;
                RequireBearerToken = server.RequireBearerToken;
                BaseUrl = NormalizeHost(string.IsNullOrWhiteSpace(server.Host) ? "http://localhost:5001/" : server.Host);
                StatusUrl = BaseUrl + "status";
                if (Uri.TryCreate(BaseUrl, UriKind.Absolute, out Uri baseUri)) Port = baseUri.Port;
            }
            catch (Exception ex)
            {
                // Same as the server: an unreadable config.json means all defaults.
                Port = 5001;
                RequireBearerToken = true;
                BaseUrl = "http://localhost:5001/";
                StatusUrl = BaseUrl + "status";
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

        /// <summary>The server section of the server's config.json, with the server's defaults.</summary>
        private sealed class ConfigMirror
        {
            public ServerMirror Server { get; set; } = new ServerMirror();
        }

        private sealed class ServerMirror
        {
            public string Host { get; set; } = "http://localhost:5001/";
            public int Port { get; set; } = 5001;
            public string Mode { get; set; } = "HttpAndStdio";
            public bool EnableCors { get; set; } = true;
            public bool RequireBearerToken { get; set; } = true;
            public bool LogHttpRequestDetails { get; set; }
        }
    }
}
