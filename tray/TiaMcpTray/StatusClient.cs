using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TiaMcpTray
{
    public enum PollOutcome
    {
        Ok,
        Unauthorized,
        Timeout,
        Unreachable,
        BadResponse
    }

    /// <summary>One parsed answer of GET /status. Missing fields read as defaults.</summary>
    public sealed class StatusSnapshot
    {
        public PollOutcome Outcome { get; set; }
        public string Error { get; set; } = "";
        public DateTime ReceivedAt { get; set; } = DateTime.Now;

        public string Version { get; set; } = "";
        public string Mode { get; set; } = "";
        public int ProcessId { get; set; }
        public bool TiaConnected { get; set; }
        public int? TiaPid { get; set; }
        public string ProjectName { get; set; } = "";
        public string ProjectPath { get; set; } = "";
        public bool PlcSimConnected { get; set; }
        public string PlcSimInstance { get; set; } = "";
        public int ToolCount { get; set; }
        public int ActiveSseSessions { get; set; }
        public long UptimeSeconds { get; set; }

        public bool HasStats { get; set; }
        public long HttpRequests { get; set; }
        public long HttpUnauthorized { get; set; }
        public long ToolCalls { get; set; }
        public long ToolErrors { get; set; }
        public long ToolCallsInProgress { get; set; }
        public string LastToolName { get; set; } = "";
        public long? LastToolSecondsAgo { get; set; }
        public long LastToolDurationMs { get; set; }
        public bool LastToolIsError { get; set; }
        public string LastErrorTool { get; set; } = "";
        public string LastErrorMessage { get; set; } = "";
        public long? LastErrorSecondsAgo { get; set; }
        public List<KeyValuePair<string, long>> TopTools { get; } = new List<KeyValuePair<string, long>>();

        internal static StatusSnapshot Parse(string json)
        {
            var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (root == null) throw new FormatException("status is not a JSON object");

            var s = new StatusSnapshot { Outcome = PollOutcome.Ok };
            s.Version = Str(root, "version");
            s.Mode = Str(root, "mode");
            s.ProcessId = (int)Num(root, "processId");
            s.TiaConnected = Bool(root, "connected");
            s.TiaPid = root.TryGetValue("attachedPid", out object pid) && pid != null ? Convert.ToInt32(pid) : (int?)null;
            s.ProjectName = Str(root, "projectName");
            s.ProjectPath = Str(root, "projectPath");
            s.ToolCount = (int)Num(root, "toolCount");
            s.ActiveSseSessions = (int)Num(root, "activeSseSessions");
            s.UptimeSeconds = Num(root, "uptimeSeconds");

            if (Obj(root, "plcsim") is Dictionary<string, object> plcsim)
            {
                s.PlcSimConnected = Bool(plcsim, "connected");
                s.PlcSimInstance = Str(plcsim, "instanceName");
            }

            if (Obj(root, "stats") is Dictionary<string, object> stats)
            {
                s.HasStats = true;
                s.UptimeSeconds = Num(stats, "uptimeSeconds", s.UptimeSeconds);
                s.HttpRequests = Num(stats, "httpRequests");
                s.HttpUnauthorized = Num(stats, "httpUnauthorized");
                s.ToolCalls = Num(stats, "toolCalls");
                s.ToolErrors = Num(stats, "toolErrors");
                s.ToolCallsInProgress = Num(stats, "toolCallsInProgress");

                if (Obj(stats, "lastToolCall") is Dictionary<string, object> last)
                {
                    s.LastToolName = Str(last, "name");
                    s.LastToolSecondsAgo = NullableNum(last, "secondsAgo");
                    s.LastToolDurationMs = Num(last, "durationMs");
                    s.LastToolIsError = Bool(last, "isError");
                }
                if (Obj(stats, "lastError") is Dictionary<string, object> err)
                {
                    s.LastErrorTool = Str(err, "tool");
                    s.LastErrorMessage = Str(err, "message");
                    s.LastErrorSecondsAgo = NullableNum(err, "secondsAgo");
                }
                if (Obj(stats, "topTools") is IEnumerable tops)
                {
                    foreach (object item in tops)
                    {
                        if (item is Dictionary<string, object> t)
                        {
                            s.TopTools.Add(new KeyValuePair<string, long>(Str(t, "name"), Num(t, "calls")));
                        }
                    }
                }
            }
            return s;
        }

        private static object Obj(Dictionary<string, object> d, string key) => d.TryGetValue(key, out object v) ? v : null;
        private static string Str(Dictionary<string, object> d, string key) => Obj(d, key) as string ?? "";
        private static bool Bool(Dictionary<string, object> d, string key) => Obj(d, key) is bool b && b;
        private static long Num(Dictionary<string, object> d, string key, long fallback = 0)
        {
            object v = Obj(d, key);
            if (v == null) return fallback;
            try { return Convert.ToInt64(v); } catch { return fallback; }
        }
        private static long? NullableNum(Dictionary<string, object> d, string key)
        {
            object v = Obj(d, key);
            if (v == null) return null;
            try { return Convert.ToInt64(v); } catch { return null; }
        }
    }

    /// <summary>Polls GET /status with the bearer token.</summary>
    public sealed class StatusClient : IDisposable
    {
        private readonly HttpClient _http;

        public StatusClient()
        {
            var handler = new HttpClientHandler { UseProxy = false };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
        }

        public async Task<StatusSnapshot> PollAsync(string url, string token)
        {
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    if (!string.IsNullOrEmpty(token))
                    {
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    }
                    using (var response = await _http.SendAsync(request).ConfigureAwait(false))
                    {
                        if (response.StatusCode == HttpStatusCode.Unauthorized)
                        {
                            return new StatusSnapshot { Outcome = PollOutcome.Unauthorized, Error = "401 Unauthorized" };
                        }
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        if (!response.IsSuccessStatusCode)
                        {
                            return new StatusSnapshot { Outcome = PollOutcome.BadResponse, Error = $"HTTP {(int)response.StatusCode}" };
                        }
                        try
                        {
                            return StatusSnapshot.Parse(body);
                        }
                        catch (Exception ex)
                        {
                            return new StatusSnapshot { Outcome = PollOutcome.BadResponse, Error = "Unexpected /status answer: " + ex.Message };
                        }
                    }
                }
            }
            catch (TaskCanceledException)
            {
                return new StatusSnapshot { Outcome = PollOutcome.Timeout, Error = "No answer within 4 s" };
            }
            catch (HttpRequestException ex)
            {
                return new StatusSnapshot { Outcome = PollOutcome.Unreachable, Error = ex.InnerException?.Message ?? ex.Message };
            }
            catch (Exception ex)
            {
                return new StatusSnapshot { Outcome = PollOutcome.Unreachable, Error = ex.Message };
            }
        }

        public void Dispose() => _http.Dispose();
    }
}
