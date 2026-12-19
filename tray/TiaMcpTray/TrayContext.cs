using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TiaMcpTray
{
    /// <summary>The notification-area icon, its menu, polling and the restart policy.</summary>
    public sealed class TrayContext : ApplicationContext
    {
        private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan StartupGrace = TimeSpan.FromSeconds(45);
        private static readonly TimeSpan RestartWindow = TimeSpan.FromMinutes(10);
        private static readonly int[] RestartDelaysSeconds = { 5, 10, 30, 60, 120 };

        private readonly TraySettings _settings;
        private readonly Control _ui;
        private readonly TrayIcons _icons = new TrayIcons();
        private readonly NotifyIcon _notify;
        private readonly ContextMenuStrip _menu;
        private readonly StatusClient _client = new StatusClient();
        private readonly ServerProcess _server;
        private readonly Timer _pollTimer;
        private readonly Timer _restartTimer;
        private readonly List<DateTime> _restarts = new List<DateTime>();

        private ServerLocation _location;
        private StatusSnapshot _last;
        private TrayView _view;
        private StatusForm _details;
        private int _restartSeq;
        private readonly System.Threading.SemaphoreSlim _gate = new System.Threading.SemaphoreSlim(1, 1);
        private int _generation; // bumped when the managed process changes; older poll results are dropped
        private bool _launchDecisionPending;
        private bool _userStopped;
        private bool _gaveUp;
        private bool _busy;
        private bool _exiting;
        private DateTime? _restartDue;
        private TrayState? _shownState;

        // Statistics section of the menu (updated in place on every poll).
        private readonly ToolStripMenuItem _miState = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _miProject = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _miPlcSim = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _miUptime = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _miCalls = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _miLast = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _miLastError = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _miTop = new ToolStripMenuItem("Most used tools");

        private readonly ToolStripMenuItem _miStart = new ToolStripMenuItem("Start server");
        private readonly ToolStripMenuItem _miStop = new ToolStripMenuItem("Stop server");
        private readonly ToolStripMenuItem _miRestart = new ToolStripMenuItem("Restart server");
        private readonly ToolStripMenuItem _miAutostart = new ToolStripMenuItem("Start with Windows");
        private readonly ToolStripMenuItem _miAutoRestart = new ToolStripMenuItem("Restart server after a crash");
        private readonly ToolStripMenuItem _miNotifications = new ToolStripMenuItem("Show notifications");

        public TrayContext(TraySettings settings, bool startServer)
        {
            _settings = settings;
            _ui = new Control();
            _ui.CreateControl();
            _ = _ui.Handle; // the handle makes BeginInvoke from worker threads possible

            _server = new ServerProcess(_ui);
            _server.Exited += OnServerExited;
            _location = ServerLocation.Resolve(_settings);

            _menu = BuildMenu();
            _notify = new NotifyIcon
            {
                Icon = _icons.For(TrayState.Grey),
                Text = "TIA MCP Server",
                ContextMenuStrip = _menu,
                Visible = true
            };
            _notify.DoubleClick += (s, e) => ShowDetails();
            _notify.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left) ShowDetails();
            };

            _pollTimer = new Timer { Interval = _settings.PollIntervalSeconds * 1000 };
            _pollTimer.Tick += async (s, e) => await PollAsync();
            _restartTimer = new Timer { Interval = 1000 };
            _restartTimer.Tick += (s, e) => OnRestartTick();

            TrayLog.Write($"Tray started. Server exe: {_location.ExePath}; status URL: {_location.StatusUrl}" +
                          (string.IsNullOrEmpty(_location.ConfigNote) ? "" : $" ({_location.ConfigNote})"));

            if (!_settings.FirstRunDone)
            {
                _settings.FirstRunDone = true;
                _settings.Save();
                if (!Autostart.IsEnabled)
                {
                    TrySetAutostart(true);
                    Notify("TIA MCP Server", "Starts with Windows from now on. Right-click the icon to change this.", ToolTipIcon.Info);
                }
            }

            _launchDecisionPending = startServer && _settings.StartServerOnLaunch;
            _userStopped = !_launchDecisionPending;
            _pollTimer.Start();
            _ = PollAsync();
        }

        // ---------------------------------------------------------------- menu

        private ContextMenuStrip BuildMenu()
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = true };
            _miState.Font = new Font(menu.Font, FontStyle.Bold);
            foreach (var item in new[] { _miState, _miProject, _miPlcSim, _miUptime, _miCalls, _miLast, _miLastError })
            {
                item.Click += (s, e) => ShowDetails();
            }
            _miTop.DropDownItems.Add(new ToolStripMenuItem("(none yet)") { Enabled = false });

            _miStart.Click += async (s, e) => await StartServerAsync(userAction: true, isRestart: false);
            _miStop.Click += async (s, e) => await StopServerAsync();
            _miRestart.Click += async (s, e) => await RestartServerAsync();

            var openLog = new ToolStripMenuItem("Open log");
            openLog.Click += (s, e) => OpenInNotepad(TrayLog.CurrentFile);
            var openLogFolder = new ToolStripMenuItem("Open log folder");
            openLogFolder.Click += (s, e) => OpenFolder(TrayLog.Directory);
            var copyUrl = new ToolStripMenuItem("Copy MCP URL");
            copyUrl.Click += (s, e) => CopyToClipboard(_location.McpUrl);
            var details = new ToolStripMenuItem("Show details…");
            details.Click += (s, e) => ShowDetails();

            _miAutostart.Click += (s, e) => TrySetAutostart(!Autostart.IsEnabled);
            _miAutoRestart.Click += (s, e) =>
            {
                _settings.AutoRestart = !_settings.AutoRestart;
                _settings.Save();
                if (!_settings.AutoRestart) CancelRestart();
                Refresh();
            };
            _miNotifications.Click += (s, e) =>
            {
                _settings.ShowNotifications = !_settings.ShowNotifications;
                _settings.Save();
                Refresh();
            };
            var editSettings = new ToolStripMenuItem("Edit settings…");
            editSettings.Click += (s, e) =>
            {
                _settings.Save(); // make sure the file exists
                OpenInNotepad(TraySettings.FilePath);
                Notify("TIA MCP Server", "Restart the tray app after editing the settings.", ToolTipIcon.Info);
            };
            var exit = new ToolStripMenuItem("Exit");
            exit.Click += async (s, e) => await ExitAsync();

            menu.Items.AddRange(new ToolStripItem[]
            {
                _miState, _miProject, _miPlcSim, _miUptime, _miCalls, _miLast, _miLastError, _miTop,
                new ToolStripSeparator(),
                details,
                new ToolStripSeparator(),
                _miStart, _miStop, _miRestart,
                new ToolStripSeparator(),
                openLog, openLogFolder, copyUrl,
                new ToolStripSeparator(),
                _miAutostart, _miAutoRestart, _miNotifications, editSettings,
                new ToolStripSeparator(),
                exit
            });
            menu.Opening += (s, e) => UpdateMenu();
            return menu;
        }

        private void UpdateMenu()
        {
            var v = _view ?? BuildView();
            var s = v.Snapshot;
            bool ok = s != null && s.Outcome == PollOutcome.Ok;

            _miState.Text = "● " + v.Headline;
            _miState.ForeColor = StateColor(v.State);

            _miProject.Visible = ok;
            _miPlcSim.Visible = ok;
            _miUptime.Visible = ok;
            _miCalls.Visible = ok && s.HasStats;
            _miLast.Visible = ok && s.HasStats && !string.IsNullOrEmpty(s.LastToolName);
            _miLastError.Visible = ok && s.HasStats && !string.IsNullOrEmpty(s.LastErrorTool);
            _miTop.Visible = ok && s.HasStats;

            if (ok)
            {
                _miProject.Text = s.TiaConnected
                    ? $"Project: {s.ProjectName} (TIA PID {s.TiaPid})"
                    : "Project: no TIA Portal instance attached";
                _miPlcSim.Text = s.PlcSimConnected ? $"PLCSIM: {s.PlcSimInstance}" : "PLCSIM: not connected";
                _miUptime.Text = $"Uptime {StatusText.Duration(s.UptimeSeconds)} · PID {s.ProcessId} · port {_location.Port}";
                if (s.HasStats)
                {
                    _miCalls.Text = $"Tool calls {StatusText.Count(s.ToolCalls)} · errors {StatusText.Count(s.ToolErrors)} · HTTP requests {StatusText.Count(s.HttpRequests)}" +
                                    (s.ToolCallsInProgress > 0 ? $" · {s.ToolCallsInProgress} running" : "");
                    _miLast.Text = $"Last call: {s.LastToolName} ({s.LastToolDurationMs} ms, {StatusText.Ago(s.LastToolSecondsAgo)})";
                    _miLastError.Text = $"Last error: {s.LastErrorTool} ({StatusText.Ago(s.LastErrorSecondsAgo)})";
                    _miLastError.ToolTipText = s.LastErrorMessage;
                    _miTop.DropDownItems.Clear();
                    if (s.TopTools.Count == 0)
                    {
                        _miTop.DropDownItems.Add(new ToolStripMenuItem("(none yet)") { Enabled = false });
                    }
                    foreach (var kv in s.TopTools)
                    {
                        _miTop.DropDownItems.Add(new ToolStripMenuItem($"{kv.Key}: {StatusText.Count(kv.Value)}") { Enabled = false });
                    }
                }
            }

            bool reachable = ok || (s != null && (s.Outcome == PollOutcome.Unauthorized || s.Outcome == PollOutcome.Timeout));
            _miStart.Enabled = !_busy && !_server.IsRunning && !reachable;
            _miStop.Enabled = !_busy && (_server.IsRunning || (ok && s.ProcessId > 0) || _restartDue.HasValue);
            _miRestart.Enabled = !_busy && _server.IsRunning;
            _miAutostart.Checked = SafeAutostartEnabled();
            _miAutoRestart.Checked = _settings.AutoRestart;
            _miNotifications.Checked = _settings.ShowNotifications;
        }

        private static Color StateColor(TrayState state)
        {
            switch (state)
            {
                case TrayState.Green: return Color.FromArgb(0x1E, 0x7E, 0x34);
                case TrayState.Yellow: return Color.FromArgb(0x9A, 0x67, 0x00);
                case TrayState.Red: return Color.FromArgb(0xB0, 0x1E, 0x28);
                default: return SystemColors.GrayText;
            }
        }

        // ---------------------------------------------------------------- polling and state

        /// <summary>
        /// One poll. Polls and starts are serialized through _gate; a poll that finds the gate taken is
        /// skipped (the next tick polls again). Results are dropped when the managed process changed
        /// (_generation) while the request ran.
        /// </summary>
        private async Task PollAsync()
        {
            if (_exiting || !_gate.Wait(0)) return;
            bool started = false;
            try
            {
                int generation = _generation;
                var result = await _client.PollAsync(_location.StatusUrl, PollToken());
                if (!Accept(result, generation)) return;

                bool managed = _server.IsRunning;
                if (result.Outcome == PollOutcome.Ok && !managed && result.ProcessId > 0 &&
                    string.Equals(result.Mode, "Http", StringComparison.OrdinalIgnoreCase))
                {
                    // A standalone HTTP server is already running (started before the tray, or the tray
                    // restarted). Servers in HttpAndStdio mode belong to an MCP client and are only shown.
                    if (_server.TryAdopt(result.ProcessId, _location.ExePath))
                    {
                        _userStopped = false;
                        _gaveUp = false;
                        CancelRestart();
                        _launchDecisionPending = false; // the tray now watches this server
                    }
                }

                // The "start on launch" decision stays pending while another server answers (one the tray
                // could not adopt, or one that exited during adoption). It is taken at the first poll that
                // finds the port free, or dropped when the user starts or stops the server.
                if (_launchDecisionPending && result.Outcome == PollOutcome.Unreachable && !managed)
                {
                    _launchDecisionPending = false;
                    started = (await StartServerCoreAsync(userAction: false, isRestart: false)).Started;
                }
            }
            finally
            {
                _gate.Release();
            }
            Refresh();
            if (started) await FollowUpPollAsync();
        }

        /// <summary>Stores a poll result unless the managed process changed since the poll began.</summary>
        private bool Accept(StatusSnapshot result, int generation)
        {
            if (generation != _generation || _exiting) return false;
            _last = result;
            return true;
        }

        private async Task FollowUpPollAsync()
        {
            await Task.Delay(1500);
            await PollAsync();
        }

        /// <summary>The token is only sent when the server requires one.</summary>
        private string PollToken() => _location.RequireBearerToken ? ServerLocation.ReadToken() : "";

        private TrayView BuildView()
        {
            var v = new TrayView
            {
                Snapshot = _last,
                Managed = _server.IsRunning,
                Owned = _server.IsOwned,
                ManagedPid = _server.Pid,
                RestartCount = RecentRestarts(),
                LastExitCode = _server.LastExitCode,
                McpUrl = _location.McpUrl,
                StatusUrl = _location.StatusUrl,
                ExePath = _location.ExePath,
                Note = _location.ConfigNote
            };

            string token = ServerLocation.ReadToken();
            var s = _last;

            if (_location.RequireBearerToken && string.IsNullOrEmpty(token))
            {
                v.State = TrayState.Red;
                v.Headline = $"{ServerLocation.TokenVariable} is not set";
                return v;
            }
            if (!_location.ExeExists && !_server.IsRunning && (s == null || s.Outcome != PollOutcome.Ok))
            {
                v.State = TrayState.Red;
                v.Headline = "TiaOpennessMcp.exe not found";
                return v;
            }

            switch (s?.Outcome)
            {
                case PollOutcome.Ok:
                    if (s.TiaConnected && s.ProjectBusy)
                    {
                        v.State = TrayState.Yellow;
                        v.Headline = "TIA Portal busy";
                    }
                    else if (s.TiaConnected && (!string.IsNullOrEmpty(s.ProjectError) || string.IsNullOrEmpty(s.ProjectName)))
                    {
                        v.State = TrayState.Yellow;
                        v.Headline = "TIA Portal project not readable";
                    }
                    else if (s.TiaConnected)
                    {
                        v.State = TrayState.Green;
                        v.Headline = "Connected to TIA Portal";
                    }
                    else
                    {
                        v.State = TrayState.Yellow;
                        v.Headline = "Running, no TIA Portal attached";
                    }
                    if (!_server.IsRunning) v.Headline += " (not managed)";
                    return v;
                case PollOutcome.Unauthorized:
                    v.State = TrayState.Red;
                    v.Headline = "Token rejected (401)";
                    return v;
                case PollOutcome.Timeout:
                    v.State = TrayState.Yellow;
                    v.Headline = "Server busy (no answer)";
                    return v;
                case PollOutcome.BadResponse:
                    v.State = TrayState.Red;
                    v.Headline = s.Error;
                    return v;
            }

            // Not reachable.
            if (_server.IsRunning)
            {
                bool starting = _server.StartedAt.HasValue && DateTime.Now - _server.StartedAt.Value < StartupGrace;
                if (!string.IsNullOrEmpty(_server.LastStartupError))
                {
                    v.State = TrayState.Red;
                    v.Headline = "HTTP listener failed: " + _server.LastStartupError;
                }
                else if (starting)
                {
                    v.State = TrayState.Yellow;
                    v.Headline = "Starting…";
                }
                else
                {
                    v.State = TrayState.Red;
                    v.Headline = "Running but not reachable";
                }
                return v;
            }
            if (_restartDue.HasValue)
            {
                int seconds = Math.Max(0, (int)Math.Ceiling((_restartDue.Value - DateTime.Now).TotalSeconds));
                v.State = TrayState.Yellow;
                v.Headline = $"Crashed, restarting in {seconds} s";
                return v;
            }
            if (_gaveUp)
            {
                v.State = TrayState.Red;
                v.Headline = "Crashed repeatedly, auto restart stopped";
                return v;
            }
            if (_userStopped)
            {
                v.State = TrayState.Grey;
                v.Headline = "Stopped";
                return v;
            }
            v.State = TrayState.Red;
            v.Headline = _server.LastExitCode.HasValue ? $"Stopped unexpectedly (exit code {_server.LastExitCode})" : "Not running";
            return v;
        }

        private void Refresh()
        {
            if (_exiting) return;
            _view = BuildView();
            _notify.Icon = _icons.For(_view.State);
            SetNotifyText(_notify, StatusText.Tooltip(_view));
            if (_menu.Visible) UpdateMenu();
            if (_details != null && _details.Visible)
            {
                _details.SetIcon(_icons.For(_view.State));
                _details.SetText(StatusText.Details(_view));
            }

            if (_shownState.HasValue && _shownState != _view.State)
            {
                if (_view.State == TrayState.Red)
                    Notify("TIA MCP Server", _view.Headline, ToolTipIcon.Error);
                else if (_view.State == TrayState.Green && _shownState == TrayState.Red)
                    Notify("TIA MCP Server", _view.Headline, ToolTipIcon.Info);
            }
            _shownState = _view.State;
        }

        /// <summary>
        /// NotifyIcon.Text throws above 63 characters on .NET Framework although Windows allows 127.
        /// Set the private field instead; fall back to a clipped text if the internals differ.
        /// </summary>
        private static void SetNotifyText(NotifyIcon icon, string text)
        {
            if (text.Length > 127) text = text.Substring(0, 127);
            try
            {
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                Type t = typeof(NotifyIcon);
                FieldInfo textField = t.GetField("text", flags);
                FieldInfo addedField = t.GetField("added", flags);
                MethodInfo update = t.GetMethod("UpdateIcon", flags);
                if (textField != null && addedField != null && update != null)
                {
                    textField.SetValue(icon, text);
                    if ((bool)addedField.GetValue(icon)) update.Invoke(icon, new object[] { true });
                    return;
                }
            }
            catch
            {
            }
            icon.Text = text.Length > 63 ? text.Substring(0, 62) + "…" : text;
        }

        // ---------------------------------------------------------------- server control

        /// <summary>Result of a start attempt; the message is shown after the gate is released.</summary>
        private sealed class StartResult
        {
            public bool Started;
            public string Message;
            public MessageBoxIcon Icon = MessageBoxIcon.Information;
        }

        private async Task StartServerAsync(bool userAction, bool isRestart, int restartSeq = 0)
        {
            if (_exiting) return;
            await _gate.WaitAsync();
            StartResult result;
            try
            {
                result = await StartServerCoreAsync(userAction, isRestart, restartSeq);
            }
            finally
            {
                _gate.Release();
            }
            Refresh();
            // Dialogs only after the gate is released, so an unattended dialog does not stop the polling.
            if (userAction && !string.IsNullOrEmpty(result.Message))
            {
                MessageBox.Show(result.Message, "TIA MCP Server", MessageBoxButtons.OK, result.Icon);
            }
            if (result.Started) await FollowUpPollAsync();
        }

        /// <summary>True when a queued crash restart is still wanted.</summary>
        private bool RestartStillWanted(int restartSeq) =>
            restartSeq == _restartSeq && _settings.AutoRestart && !_userStopped && !_exiting;

        /// <summary>Starts the server unless something already answers on its port. Caller holds _gate.</summary>
        private async Task<StartResult> StartServerCoreAsync(bool userAction, bool isRestart, int restartSeq = 0)
        {
            var result = new StartResult();
            if (_server.IsRunning || _exiting) return result;
            if (isRestart && !RestartStillWanted(restartSeq)) return result;
            if (!isRestart) CancelRestart();
            _location = ServerLocation.Resolve(_settings);
            if (userAction)
            {
                _gaveUp = false;
                _restarts.Clear();
                _launchDecisionPending = false;
            }

            string token = ServerLocation.ReadToken();
            if (_location.RequireBearerToken && string.IsNullOrEmpty(token))
            {
                TrayLog.Write($"Not starting: {ServerLocation.TokenVariable} is not set.");
                result.Message = $"Set the environment variable {ServerLocation.TokenVariable} (see the README, \"Bearer Token Authentication\") and start the server again.";
                result.Icon = MessageBoxIcon.Warning;
                return result;
            }

            // Anything that accepts a connection on the port (any HTTP answer, a reset or a timeout)
            // means a second server could not bind it.
            int generation = _generation;
            var probe = await _client.PollAsync(_location.StatusUrl, PollToken());
            if (probe.Outcome != PollOutcome.Unreachable)
            {
                Accept(probe, generation);
                TrayLog.Write($"Not starting: {_location.StatusUrl} already answers ({probe.Outcome}).");
                result.Message = $"Something already answers on {_location.BaseUrl} ({probe.Outcome}). Not starting a second server.";
                return result;
            }
            if (_server.IsRunning || _exiting) return result;
            if (isRestart && !RestartStillWanted(restartSeq)) return result;
            if (!userAction && _userStopped) return result; // Stop was pressed while the port was checked

            try
            {
                _generation++;
                _server.Start(_location, _settings.ServerArguments, token);
                _userStopped = false;
                if (isRestart) _restarts.Add(DateTime.Now);
                result.Started = true;
            }
            catch (Exception ex)
            {
                TrayLog.Write("Start failed: " + ex.Message);
                result.Message = "Could not start the server: " + ex.Message;
                result.Icon = MessageBoxIcon.Error;
            }
            return result;
        }

        private async Task StopServerAsync()
        {
            if (_busy) return;
            _busy = true;
            _userStopped = true;
            _launchDecisionPending = false;
            CancelRestart();
            try
            {
                if (_server.IsRunning)
                {
                    bool wasOwned = _server.IsOwned;
                    if (!await _server.StopAsync(StopTimeout) && !wasOwned)
                    {
                        MessageBox.Show(
                            "The adopted server did not accept the shutdown request. Stop it where it was started.",
                            "TIA MCP Server", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
                else if (_last != null && _last.Outcome == PollOutcome.Ok && _last.ProcessId > 0)
                {
                    bool stopped = await ServerProcess.RequestShutdownAsync(_last.ProcessId, StopTimeout);
                    if (!stopped)
                    {
                        MessageBox.Show(
                            $"The server (PID {_last.ProcessId}) was not started by the tray and did not accept the shutdown request. Stop it where it was started.",
                            "TIA MCP Server", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
            }
            finally
            {
                _busy = false;
            }
            await PollAsync();
        }

        private async Task RestartServerAsync()
        {
            await StopServerAsync();
            await StartServerAsync(userAction: true, isRestart: false);
        }

        private void OnServerExited(int? exitCode, bool expected)
        {
            if (_exiting) return;
            _generation++;
            _last = null; // the snapshot belonged to the process that just exited
            if (expected || _userStopped)
            {
                Refresh();
                return;
            }

            Notify("TIA MCP Server", $"The server stopped unexpectedly (exit code {(exitCode.HasValue ? exitCode.Value.ToString() : "unknown")}).", ToolTipIcon.Error);
            if (_settings.AutoRestart)
            {
                int recent = RecentRestarts();
                if (recent >= RestartDelaysSeconds.Length)
                {
                    _gaveUp = true;
                    TrayLog.Write($"Server crashed {recent} times within {RestartWindow.TotalMinutes:0} minutes; not restarting it again.");
                    Notify("TIA MCP Server", "The server keeps crashing. Auto restart stopped; check the log.", ToolTipIcon.Error);
                }
                else
                {
                    int delay = RestartDelaysSeconds[recent];
                    _restartDue = DateTime.Now.AddSeconds(delay);
                    _restartTimer.Start();
                    TrayLog.Write($"Restarting the server in {delay} s.");
                }
            }
            Refresh();
        }

        private void OnRestartTick()
        {
            if (!_restartDue.HasValue)
            {
                _restartTimer.Stop();
                return;
            }
            if (DateTime.Now < _restartDue.Value)
            {
                Refresh(); // countdown in the tooltip
                return;
            }
            _restartTimer.Stop();
            _restartDue = null;
            _ = StartServerAsync(userAction: false, isRestart: true, restartSeq: _restartSeq);
        }

        private void CancelRestart()
        {
            _restartSeq++; // a restart already dispatched to StartServerAsync checks this and gives up
            _restartDue = null;
            _restartTimer.Stop();
        }

        private int RecentRestarts()
        {
            DateTime cutoff = DateTime.Now - RestartWindow;
            _restarts.RemoveAll(t => t < cutoff);
            return _restarts.Count;
        }

        private async Task ExitAsync()
        {
            if (_exiting) return;
            _exiting = true;
            _pollTimer.Stop();
            CancelRestart();
            if (_server.IsRunning)
            {
                _notify.Text = "TIA MCP Server: stopping…";
                await _server.StopAsync(StopTimeout);
            }
            TrayLog.Write("Tray exiting.");
            _notify.Visible = false;
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _pollTimer.Dispose();
                _restartTimer.Dispose();
                _notify.Visible = false;
                _notify.Dispose();
                _menu.Dispose();
                _details?.Dispose();
                _client.Dispose();
                _icons.Dispose();
                _ui.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------------------------------------------------------------- helpers

        private void ShowDetails()
        {
            if (_details == null || _details.IsDisposed)
            {
                _details = new StatusForm(_icons.For(_view?.State ?? TrayState.Grey));
            }
            _view = _view ?? BuildView();
            _details.SetText(StatusText.Details(_view));
            _details.Show();
            if (_details.WindowState == FormWindowState.Minimized) _details.WindowState = FormWindowState.Normal;
            _details.Activate();
            _ = PollAsync();
        }

        private void TrySetAutostart(bool enabled)
        {
            try
            {
                Autostart.Set(enabled);
            }
            catch (Exception ex)
            {
                TrayLog.Write("Autostart change failed: " + ex.Message);
                MessageBox.Show("Could not change the autostart entry: " + ex.Message, "TIA MCP Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static bool SafeAutostartEnabled()
        {
            try { return Autostart.IsEnabled; } catch { return false; }
        }

        private void Notify(string title, string text, ToolTipIcon icon)
        {
            if (!_settings.ShowNotifications || _notify == null || string.IsNullOrEmpty(text)) return;
            try { _notify.ShowBalloonTip(5000, title, text, icon); } catch { }
        }

        private static void CopyToClipboard(string text)
        {
            try { Clipboard.SetText(text); } catch { }
        }

        private static void OpenInNotepad(string path)
        {
            try
            {
                if (!System.IO.File.Exists(path))
                {
                    System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path) ?? ".");
                    System.IO.File.AppendAllText(path, "");
                }
                Process.Start("notepad.exe", "\"" + path + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "TIA MCP Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void OpenFolder(string path)
        {
            try
            {
                System.IO.Directory.CreateDirectory(path);
                Process.Start("explorer.exe", "\"" + path + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "TIA MCP Server", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
