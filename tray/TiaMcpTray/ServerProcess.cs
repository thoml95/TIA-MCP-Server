using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TiaMcpTray
{
    /// <summary>
    /// The server process the tray manages: one it started (output goes to the tray log) or one it
    /// found already running and adopted (same executable, output not captured).
    /// </summary>
    public sealed class ServerProcess : IDisposable
    {
        private readonly ISynchronizeInvoke _ui;
        private Process _process;
        private bool _stopRequested;

        public ServerProcess(ISynchronizeInvoke ui)
        {
            _ui = ui;
        }

        /// <summary>Raised on the UI thread. expected is true when Stop asked for the exit.</summary>
        public event Action<int?, bool> Exited;

        public bool IsRunning
        {
            get
            {
                try { return _process != null && !_process.HasExited; }
                catch { return false; }
            }
        }

        public int? Pid => IsRunning ? _process.Id : (int?)null;

        /// <summary>True when the tray started the process itself (and captures its output).</summary>
        public bool IsOwned { get; private set; }

        public DateTime? StartedAt { get; private set; }

        public int? LastExitCode { get; private set; }

        /// <summary>The last startup failure the server printed (for example a missing bearer token).</summary>
        public string LastStartupError { get; private set; } = "";

        public void Start(ServerLocation location, string arguments, string token)
        {
            if (IsRunning) return;
            if (!location.ExeExists)
            {
                throw new FileNotFoundException("TiaOpennessMcp.exe not found. Build the server or set ServerExePath in the tray settings.", location.ExePath);
            }

            // TIA_MCP_UTF8_OUTPUT=1 makes the server write UTF-8 to the redirected streams.
            var utf8 = new UTF8Encoding(false);
            var psi = new ProcessStartInfo(location.ExePath, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(location.ExePath) ?? "",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = utf8,
                StandardErrorEncoding = utf8
            };
            psi.EnvironmentVariables["TIA_MCP_UTF8_OUTPUT"] = "1";
            if (!string.IsNullOrEmpty(token))
            {
                psi.EnvironmentVariables[ServerLocation.TokenVariable] = token;
            }

            var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (s, e) => OnOutput(process, e.Data);
            process.ErrorDataReceived += (s, e) => OnOutput(process, e.Data);
            process.Exited += (s, e) => OnProcessExited(process);

            LastStartupError = "";
            _stopRequested = false;
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            _process = process;
            IsOwned = true;
            StartedAt = DateTime.Now;
            TrayLog.Write($"Started server PID {process.Id}: \"{location.ExePath}\" {arguments}");
        }

        /// <summary>Watches a server that is already running. Only adopts the expected executable.</summary>
        public bool TryAdopt(int pid, string expectedExePath)
        {
            if (IsRunning || pid <= 0) return false;
            try
            {
                var process = Process.GetProcessById(pid);
                // Fail closed: adopt only when the executable path is readable and is the expected one.
                string path = "";
                try { path = process.MainModule?.FileName ?? ""; } catch { }
                if (path.Length == 0 ||
                    !string.Equals(Path.GetFullPath(path), Path.GetFullPath(expectedExePath), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                // Subscribe first: Exited is raised once, possibly right when EnableRaisingEvents is set.
                process.Exited += (s, e) => OnProcessExited(process);
                process.EnableRaisingEvents = true;
                _stopRequested = false;
                _process = process;
                IsOwned = false;
                try { StartedAt = process.StartTime; } catch { StartedAt = DateTime.Now; }
                TrayLog.Write($"Adopted running server PID {pid} ({path}). Its output is not captured.");
                return true; // an exit before EnableRaisingEvents still raises Exited
            }
            catch (Exception ex)
            {
                TrayLog.Write($"Could not adopt server PID {pid}: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Asks the server to shut down cleanly. A server the tray started is killed after the timeout;
        /// an adopted one never is. Returns true when the process has exited.
        /// </summary>
        public async Task<bool> StopAsync(TimeSpan timeout)
        {
            var process = _process;
            if (process == null) return true;
            _stopRequested = true;
            // No ConfigureAwait(false): the caller is the UI thread, and the flag below is read there.
            bool exited = await StopProcessAsync(process, timeout, allowKill: IsOwned);
            if (!exited && ReferenceEquals(process, _process)) _stopRequested = false;
            return exited;
        }

        /// <summary>
        /// Shuts down any TiaOpennessMcp process by PID through its shutdown event (no kill).
        /// Used for a server the tray did not start. Returns false when the server has no shutdown
        /// event (older build) or did not exit in time.
        /// </summary>
        public static async Task<bool> RequestShutdownAsync(int pid, TimeSpan timeout)
        {
            try
            {
                var process = Process.GetProcessById(pid);
                return await StopProcessAsync(process, timeout, allowKill: false).ConfigureAwait(false);
            }
            catch (ArgumentException)
            {
                return true; // already gone
            }
        }

        private static async Task<bool> StopProcessAsync(Process process, TimeSpan timeout, bool allowKill)
        {
            int pid;
            try
            {
                if (process.HasExited) return true;
                pid = process.Id;
            }
            catch
            {
                return true;
            }

            bool signalled = false;
            try
            {
                if (EventWaitHandle.TryOpenExisting($"Local\\TiaOpennessMcp_Shutdown_{pid}", out EventWaitHandle shutdown))
                {
                    using (shutdown) shutdown.Set();
                    signalled = true;
                    TrayLog.Write($"Asked server PID {pid} to shut down.");
                }
            }
            catch (Exception ex)
            {
                TrayLog.Write($"Shutdown event for PID {pid} not usable: {ex.Message}");
            }

            bool exited = signalled && await Task.Run(() => WaitForExitSafe(process, (int)timeout.TotalMilliseconds)).ConfigureAwait(false);
            if (exited) return true;
            if (!allowKill) return false;

            TrayLog.Write(signalled
                ? $"Server PID {pid} did not exit within {timeout.TotalSeconds:0} s, killing it."
                : $"Server PID {pid} has no shutdown event (older build), killing it.");
            try { process.Kill(); } catch (Exception ex) { TrayLog.Write($"Kill failed: {ex.Message}"); }
            return await Task.Run(() => WaitForExitSafe(process, 5000)).ConfigureAwait(false);
        }

        /// <summary>WaitForExit that treats an exited or released process as exited.</summary>
        private static bool WaitForExitSafe(Process process, int milliseconds)
        {
            try { return process.WaitForExit(milliseconds); }
            catch (InvalidOperationException) { return true; }
            catch (System.ComponentModel.Win32Exception) { return true; }
        }

        private void OnOutput(Process source, string line)
        {
            if (line == null) return;
            TrayLog.WriteServer(line);
            if (line.Contains("[Program] Failed to start HTTP server:") || line.Contains("Fallback listener failed:"))
            {
                int colon = line.IndexOf(": ", StringComparison.Ordinal);
                string message = colon >= 0 ? line.Substring(colon + 2).Trim() : line.Trim();
                // Output can arrive after the process was replaced: only the current process may set the error.
                void Apply()
                {
                    if (ReferenceEquals(source, _process)) LastStartupError = message;
                }
                try { _ui.BeginInvoke((Action)Apply, null); } catch { }
            }
        }

        private void OnProcessExited(Process process)
        {
            void Handle()
            {
                if (!ReferenceEquals(process, _process)) return;
                int? code = null;
                try { code = process.ExitCode; } catch { }
                bool expected = _stopRequested;
                LastExitCode = code;
                _process = null;
                StartedAt = null;
                TrayLog.Write($"Server exited (code {(code.HasValue ? code.Value.ToString() : "unknown")}, {(expected ? "requested" : "unexpected")}).");
                // Not disposed here: a Stop may still be waiting on this Process object on a worker thread.
                Exited?.Invoke(code, expected);
            }

            // Always deferred: Process.HasExited can raise Exited synchronously inside IsRunning, and the
            // handler must not change tray state in the middle of a caller's expression.
            try
            {
                _ui.BeginInvoke((Action)Handle, null);
            }
            catch (Exception ex)
            {
                // The UI is gone (tray exiting).
                TrayLog.Write($"Exit notification dropped: {ex.Message}");
            }
        }

        public void Dispose()
        {
            // Leaves a running server alone; TrayContext stops it on Exit when the user asks.
        }
    }
}
