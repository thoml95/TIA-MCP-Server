using System;
using System.Drawing;
using System.Windows.Forms;

namespace TiaMcpTray
{
    /// <summary>The details window (double-click on the icon). Closing only hides it.</summary>
    public sealed class StatusForm : Form
    {
        private readonly TextBox _text;

        public StatusForm(Icon icon)
        {
            Text = "TIA MCP Server status";
            Icon = icon;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(720, 520);
            MinimumSize = new Size(480, 320);
            ShowInTaskbar = true;

            _text = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9.5f),
                BackColor = SystemColors.Window
            };

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Padding = new Padding(6)
            };
            var close = new Button { Text = "Close", AutoSize = true };
            close.Click += (s, e) => Hide();
            var copy = new Button { Text = "Copy", AutoSize = true };
            copy.Click += (s, e) =>
            {
                try { Clipboard.SetText(_text.Text); } catch { }
            };
            buttons.Controls.Add(close);
            buttons.Controls.Add(copy);

            Controls.Add(_text);
            Controls.Add(buttons);
            CancelButton = close;
        }

        public void SetIcon(Icon icon) => Icon = icon;

        public void SetText(string text)
        {
            if (_text.Text == text) return;
            int caret = _text.SelectionStart;
            _text.Text = text;
            _text.SelectionStart = Math.Min(caret, _text.TextLength);
            _text.SelectionLength = 0;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }
    }
}
