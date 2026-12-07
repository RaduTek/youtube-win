using System;
using System.Drawing;
using System.Windows.Forms;

namespace YouTube.Player
{
    /// <summary>
    /// Borderless window the video renderer draws into. It's placed over the video area of the main window,
    /// so the video is drawn by the renderer itself and not through WPF's (slow on the target hardware)
    /// composition.
    /// It's owned by the main window and never takes activation, so keyboard input stays with the main window.
    /// </summary>
    public class PlayerHostForm : Form
    {
        /// <summary>
        /// Message the filter graph posts its events with
        /// </summary>
        internal const int GraphNotifyMessage = 0x8000 + 1; // WM_APP + 1

        private const int WM_DISPLAYCHANGE = 0x007E;
        private const int WM_LBUTTONDOWN = 0x0201;
        private const int WM_LBUTTONUP = 0x0202;
        private const int WM_LBUTTONDBLCLK = 0x0203;
        private const int WM_MOUSEMOVE = 0x0200;

        private IPlaybackEngine graph;
        private bool pressed; // the left button went down on this window (a click needs both)

        public PlayerHostForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Text = "YouTube Video";

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
        }

        /// <summary>
        /// Left click on the video: pressed and released on it. Not raised for the release of a double-click,
        /// or of a press on another window (the window was moved or grown under the mouse in between).
        /// </summary>
        public event EventHandler Clicked;

        public event EventHandler DoubleClicked;

        public event EventHandler MouseMoved;

        /// <summary>
        /// The filter graph has events (IPlaybackEngine.HandleNotify)
        /// </summary>
        public event EventHandler GraphNotify;

        /// <summary>
        /// The player drawing into this window
        /// </summary>
        internal IPlaybackEngine Graph
        {
            get { return graph; }
            set
            {
                graph = value;
                if (graph != null) graph.SetVideoRect(ClientSize.Width, ClientSize.Height);
                Invalidate();
            }
        }

        /// <summary>
        /// Creates the window without showing anything on screen
        /// </summary>
        public void Initialize(IntPtr owner)
        {
            Location = new Point(-32000, -32000);
            Size = new Size(16, 9);

            Show();
            NativeMethods.SetOwner(Handle, owner);
            NativeMethods.Hide(Handle);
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
                cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (graph != null) graph.SetVideoRect(ClientSize.Width, ClientSize.Height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (graph != null && graph.PaintsWindow)
            {
                var hdc = e.Graphics.GetHdc();
                try
                {
                    graph.Repaint(hdc);
                }
                finally
                {
                    e.Graphics.ReleaseHdc(hdc);
                }
                return;
            }

            e.Graphics.Clear(Color.Black);
        }

        protected override void WndProc(ref Message m)
        {
            switch (m.Msg)
            {
                case NativeMethods.WM_MOUSEACTIVATE:
                    // clicks on the video don't activate this window
                    m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
                    return;

                case WM_LBUTTONDOWN:
                    pressed = true;
                    break;

                case WM_LBUTTONUP:
                    if (pressed)
                    {
                        pressed = false;
                        if (Clicked != null) Clicked(this, EventArgs.Empty);
                    }
                    break;

                case WM_LBUTTONDBLCLK:
                    pressed = false;
                    if (DoubleClicked != null) DoubleClicked(this, EventArgs.Empty);
                    break;

                case WM_MOUSEMOVE:
                    if (MouseMoved != null) MouseMoved(this, EventArgs.Empty);
                    break;

                case WM_DISPLAYCHANGE:
                    if (graph != null) graph.DisplayModeChanged();
                    break;

                case GraphNotifyMessage:
                    if (GraphNotify != null) GraphNotify(this, EventArgs.Empty);
                    return;
            }

            base.WndProc(ref m);
        }
    }
}
