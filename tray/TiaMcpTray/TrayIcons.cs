using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TiaMcpTray
{
    public enum TrayState
    {
        /// <summary>Server answers and is attached to a TIA Portal project.</summary>
        Green,
        /// <summary>Server answers but no TIA Portal project is attached, or it is starting / busy.</summary>
        Yellow,
        /// <summary>Server crashed, cannot start, or rejects the token.</summary>
        Red,
        /// <summary>Server stopped on purpose.</summary>
        Grey
    }

    /// <summary>Status icons drawn at runtime (a coloured disc with a white "M"), so no .ico files are needed.</summary>
    public sealed class TrayIcons : IDisposable
    {
        private readonly Icon _green;
        private readonly Icon _yellow;
        private readonly Icon _red;
        private readonly Icon _grey;

        public TrayIcons()
        {
            _green = Draw(Color.FromArgb(0x2E, 0xA0, 0x43));
            _yellow = Draw(Color.FromArgb(0xE3, 0xA0, 0x08));
            _red = Draw(Color.FromArgb(0xD1, 0x24, 0x2F));
            _grey = Draw(Color.FromArgb(0x80, 0x80, 0x80));
        }

        public Icon For(TrayState state)
        {
            switch (state)
            {
                case TrayState.Green: return _green;
                case TrayState.Yellow: return _yellow;
                case TrayState.Red: return _red;
                default: return _grey;
            }
        }

        private static Icon Draw(Color fill)
        {
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    var disc = new RectangleF(0.5f, 0.5f, size - 1.5f, size - 1.5f);
                    using (var brush = new SolidBrush(fill))
                    {
                        g.FillEllipse(brush, disc);
                    }
                    using (var pen = new Pen(ControlPaint.Dark(fill, 0.2f), Math.Max(1f, size / 16f)))
                    {
                        g.DrawEllipse(pen, disc);
                    }
                    using (var font = new Font("Segoe UI", size * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString("M", font, Brushes.White, new RectangleF(0, 0.5f, size, size), format);
                    }
                }

                IntPtr handle = bmp.GetHicon();
                try
                {
                    using (var temp = Icon.FromHandle(handle))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(handle);
                }
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr handle);

        public void Dispose()
        {
            _green.Dispose();
            _yellow.Dispose();
            _red.Dispose();
            _grey.Dispose();
        }
    }
}
