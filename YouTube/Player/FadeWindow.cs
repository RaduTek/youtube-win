using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YouTube.Player
{
    /// <summary>
    /// A black window covering the monitor that fades in and out when entering and leaving full screen,
    /// standing in for the (black) full screen window, under the video window.
    ///
    /// The window's alpha is a single value (layered window attributes, not per-pixel alpha): nothing is
    /// redrawn while it fades, desktop composition (DWM) blends it. Only used with DWM on; without it,
    /// full screen switches at once.
    ///
    /// Topmost, click-through, and never activated.
    /// </summary>
    internal sealed class FadeWindow : Form
    {
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOPMOST = 0x00000008;
        private const int LWA_ALPHA = 0x2;

        public FadeWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Location = new Point(-32000, -32000);
            Size = new Size(1, 1);
        }

        protected override bool ShowWithoutActivation
        {
            get { return true; }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOPMOST
                    | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        /// <summary>
        /// Shows the window over a rectangle (device pixels), at an alpha from 0 (clear) to 1 (black),
        /// at the top of the topmost windows
        /// </summary>
        public void Cover(int x, int y, int width, int height, double alpha)
        {
            SetAlpha(alpha);
            NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, x, y, width, height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
        }

        public void SetAlpha(double alpha)
        {
            var value = (byte)Math.Round(Math.Max(0, Math.Min(1, alpha)) * 255);
            SetLayeredWindowAttributes(Handle, 0, value, LWA_ALPHA);
        }

        public void HideFade()
        {
            NativeMethods.Hide(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
                return;
            }

            base.WndProc(ref m);
        }

        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, int colorKey, byte alpha, int flags);
    }
}
