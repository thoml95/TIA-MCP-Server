using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace TiaOpennessMcp.Server
{
    /// <summary>
    /// Process-wide usage counters reported by GET /status (stats object). Counts tool calls from
    /// every transport (stdio and HTTP/SSE) and HTTP requests. All members are thread-safe.
    /// </summary>
    public static class ServerStats
    {
        private const int MaxErrorMessageLength = 300;

        private static readonly object Gate = new object();
        private static readonly ConcurrentDictionary<string, long> CallsByTool = new ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase); // same comparer as the tool registry

        private static long _httpRequests;
        private static long _httpUnauthorized;
        private static long _toolCalls;
        private static long _toolErrors;
        private static long _toolCallsInProgress;

        private static string? _lastToolName;
        private static DateTime? _lastToolAtUtc;
        private static long _lastToolDurationMs;
        private static bool _lastToolIsError;

        private static string? _lastErrorTool;
        private static string? _lastErrorMessage;
        private static DateTime? _lastErrorAtUtc;

        public static DateTime StartedUtc { get; } = ProcessStartUtc();

        private static DateTime ProcessStartUtc()
        {
            try { return System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime(); }
            catch { return DateTime.UtcNow; }
        }

        public static void RecordHttpRequest() => Interlocked.Increment(ref _httpRequests);

        public static void RecordHttpUnauthorized() => Interlocked.Increment(ref _httpUnauthorized);

        public static void ToolCallStarted() => Interlocked.Increment(ref _toolCallsInProgress);

        /// <summary>
        /// Records one finished tool call. Call once per <see cref="ToolCallStarted"/>. Pass only registered
        /// tool names (the caller maps unknown names to one placeholder), so clients cannot grow the table.
        /// </summary>
        public static void ToolCallFinished(string toolName, long durationMs, bool isError, string? errorMessage)
        {
            Interlocked.Decrement(ref _toolCallsInProgress);
            Interlocked.Increment(ref _toolCalls);
            if (isError) Interlocked.Increment(ref _toolErrors);
            CallsByTool.AddOrUpdate(toolName, 1, (_, n) => n + 1);

            DateTime now = DateTime.UtcNow;
            lock (Gate)
            {
                _lastToolName = toolName;
                _lastToolAtUtc = now;
                _lastToolDurationMs = durationMs;
                _lastToolIsError = isError;
                if (isError)
                {
                    _lastErrorTool = toolName;
                    _lastErrorMessage = Truncate(errorMessage ?? "", MaxErrorMessageLength);
                    _lastErrorAtUtc = now;
                }
            }
        }

        /// <summary>A snapshot for the /status JSON (camelCase names, UTC times in ISO 8601).</summary>
        public static Dictionary<string, object?> Snapshot(int topToolCount = 5)
        {
            DateTime now = DateTime.UtcNow;
            var result = new Dictionary<string, object?>
            {
                ["startedAt"] = StartedUtc.ToString("o"),
                ["uptimeSeconds"] = (long)(now - StartedUtc).TotalSeconds,
                ["httpRequests"] = Interlocked.Read(ref _httpRequests),
                ["httpUnauthorized"] = Interlocked.Read(ref _httpUnauthorized),
                ["toolCalls"] = Interlocked.Read(ref _toolCalls),
                ["toolErrors"] = Interlocked.Read(ref _toolErrors),
                ["toolCallsInProgress"] = Math.Max(0, Interlocked.Read(ref _toolCallsInProgress)),
                // ToArray takes a consistent snapshot; LINQ over the live dictionary can throw while tools are recorded.
                ["topTools"] = CallsByTool.ToArray()
                    .OrderByDescending(kv => kv.Value)
                    .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                    .Take(topToolCount)
                    .Select(kv => new Dictionary<string, object> { ["name"] = kv.Key, ["calls"] = kv.Value })
                    .ToList()
            };

            lock (Gate)
            {
                result["lastToolCall"] = _lastToolName == null
                    ? null
                    : new Dictionary<string, object?>
                    {
                        ["name"] = _lastToolName,
                        ["at"] = _lastToolAtUtc?.ToString("o"),
                        ["secondsAgo"] = _lastToolAtUtc.HasValue ? (long)(now - _lastToolAtUtc.Value).TotalSeconds : (long?)null,
                        ["durationMs"] = _lastToolDurationMs,
                        ["isError"] = _lastToolIsError
                    };
                result["lastError"] = _lastErrorTool == null
                    ? null
                    : new Dictionary<string, object?>
                    {
                        ["tool"] = _lastErrorTool,
                        ["message"] = _lastErrorMessage,
                        ["at"] = _lastErrorAtUtc?.ToString("o"),
                        ["secondsAgo"] = _lastErrorAtUtc.HasValue ? (long)(now - _lastErrorAtUtc.Value).TotalSeconds : (long?)null
                    };
            }

            return result;
        }

        private static string Truncate(string text, int max)
        {
            text = text.Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length <= max ? text : text.Substring(0, max - 3) + "...";
        }
    }
}
