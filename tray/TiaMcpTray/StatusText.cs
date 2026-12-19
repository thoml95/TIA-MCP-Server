using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TiaMcpTray
{
    /// <summary>Everything the tooltip, the menu and the details window show for one poll.</summary>
    public sealed class TrayView
    {
        public TrayState State { get; set; }
        public string Headline { get; set; } = "";
        public StatusSnapshot Snapshot { get; set; }
        public bool Managed { get; set; }
        public bool Owned { get; set; }
        public int? ManagedPid { get; set; }
        public int RestartCount { get; set; }
        public int? LastExitCode { get; set; }
        public string McpUrl { get; set; } = "";
        public string StatusUrl { get; set; } = "";
        public string ExePath { get; set; } = "";
        public string Note { get; set; } = "";
    }

    public static class StatusText
    {
        public static string Duration(long seconds)
        {
            if (seconds < 0) seconds = 0;
            var t = TimeSpan.FromSeconds(seconds);
            if (t.TotalDays >= 1) return $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes}m";
            if (t.TotalHours >= 1) return $"{t.Hours}h {t.Minutes}m";
            if (t.TotalMinutes >= 1) return $"{t.Minutes}m {t.Seconds}s";
            return $"{t.Seconds}s";
        }

        public static string Ago(long? seconds) => seconds.HasValue ? Duration(seconds.Value) + " ago" : "";

        public static string Count(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

        private static string Clip(string text, int max) =>
            string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text.Substring(0, max - 1) + "…";

        /// <summary>Tooltip, at most 127 characters (the notification area limit).</summary>
        public static string Tooltip(TrayView v)
        {
            var lines = new List<string> { Clip("TIA MCP: " + v.Headline, 60) };
            var s = v.Snapshot;
            if (s != null && s.Outcome == PollOutcome.Ok)
            {
                if (s.TiaConnected && !string.IsNullOrEmpty(s.ProjectName)) lines.Add(Clip("Project: " + s.ProjectName, 40));
                if (s.HasStats)
                {
                    lines.Add($"Up {Duration(s.UptimeSeconds)} | {Count(s.ToolCalls)} calls | {Count(s.ToolErrors)} err");
                    if (!string.IsNullOrEmpty(s.LastToolName)) lines.Add(Clip($"Last: {s.LastToolName} {Ago(s.LastToolSecondsAgo)}", 40));
                }
                else
                {
                    lines.Add($"Up {Duration(s.UptimeSeconds)}");
                }
            }

            var sb = new StringBuilder();
            foreach (string line in lines)
            {
                string next = sb.Length == 0 ? line : "\n" + line;
                if (sb.Length + next.Length > 127) break;
                sb.Append(next);
            }
            return sb.ToString();
        }

        /// <summary>Multi-line text for the details window.</summary>
        public static string Details(TrayView v)
        {
            var sb = new StringBuilder();
            var s = v.Snapshot;
            sb.AppendLine($"State:           {v.Headline}");
            sb.AppendLine($"MCP endpoint:    {v.McpUrl}");
            sb.AppendLine($"Status endpoint: {v.StatusUrl}");
            sb.AppendLine($"Server exe:      {v.ExePath}");
            if (v.Managed)
            {
                sb.AppendLine($"Server process:  PID {v.ManagedPid} ({(v.Owned ? "started by the tray" : "adopted, output not captured")})");
            }
            else if (s != null && s.Outcome == PollOutcome.Ok)
            {
                sb.AppendLine($"Server process:  PID {s.ProcessId} (not managed by the tray)");
            }
            if (v.RestartCount > 0) sb.AppendLine($"Auto restarts:   {v.RestartCount} in the last 10 minutes");
            if (v.LastExitCode.HasValue) sb.AppendLine($"Last exit code:  {v.LastExitCode}");
            if (!string.IsNullOrEmpty(v.Note)) sb.AppendLine($"Note:            {v.Note}");

            if (s != null && s.Outcome == PollOutcome.Ok)
            {
                sb.AppendLine();
                sb.AppendLine($"Version:         {s.Version} (mode {s.Mode}, {s.ToolCount} tools)");
                sb.AppendLine($"Uptime:          {Duration(s.UptimeSeconds)}");
                sb.AppendLine($"TIA Portal:      {(s.TiaConnected ? $"attached to PID {s.TiaPid}" : "not attached")}");
                if (s.TiaConnected)
                {
                    sb.AppendLine($"Project:         {s.ProjectName}");
                    sb.AppendLine($"Project path:    {s.ProjectPath}");
                }
                sb.AppendLine($"PLCSIM Advanced: {(s.PlcSimConnected ? "connected to " + s.PlcSimInstance : "not connected")}");
                sb.AppendLine($"SSE sessions:    {s.ActiveSseSessions}");

                if (s.HasStats)
                {
                    sb.AppendLine();
                    sb.AppendLine($"HTTP requests:   {Count(s.HttpRequests)} ({Count(s.HttpUnauthorized)} rejected with 401)");
                    sb.AppendLine($"Tool calls:      {Count(s.ToolCalls)} ({Count(s.ToolErrors)} errors, {s.ToolCallsInProgress} running)");
                    if (!string.IsNullOrEmpty(s.LastToolName))
                    {
                        sb.AppendLine($"Last tool call:  {s.LastToolName}, {s.LastToolDurationMs} ms, {Ago(s.LastToolSecondsAgo)}{(s.LastToolIsError ? " (error)" : "")}");
                    }
                    if (!string.IsNullOrEmpty(s.LastErrorTool))
                    {
                        sb.AppendLine($"Last error:      {s.LastErrorTool}, {Ago(s.LastErrorSecondsAgo)}");
                        sb.AppendLine($"                 {s.LastErrorMessage}");
                    }
                    if (s.TopTools.Count > 0)
                    {
                        sb.AppendLine("Most used tools:");
                        foreach (var kv in s.TopTools)
                        {
                            sb.AppendLine($"  {Count(kv.Value),7}  {kv.Key}");
                        }
                    }
                }
                else
                {
                    sb.AppendLine();
                    sb.AppendLine("This server build reports no usage statistics (update the server).");
                }
            }
            else if (s != null && !string.IsNullOrEmpty(s.Error))
            {
                sb.AppendLine();
                sb.AppendLine($"Last poll:       {s.Error}");
            }

            sb.AppendLine();
            sb.AppendLine($"Log file:        {TrayLog.CurrentFile}");
            sb.AppendLine($"Settings:        {TraySettings.FilePath}");
            return sb.ToString();
        }
    }
}
