using System;
using System.Drawing;
using System.Windows.Forms;

namespace YouTube.Player
{
    /// <summary>
    /// Borderless WinForms window holding the Windows Media Player control. It's placed over the
    /// video area of the main window, so the video is drawn by WMP itself and not through WPF's
    /// (slow on the target hardware) composition.
    /// It's owned by the main window and never takes activation, so keyboard input stays with the main window.
    /// </summary>
    public class PlayerHostForm : Form
    {
        public AxWMPLib.AxWindowsMediaPlayer Player { get; private set; }

        public PlayerHostForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Text = "YouTube Video";

            Player = new AxWMPLib.AxWindowsMediaPlayer();
            Player.Dock = DockStyle.Fill;
            Player.TabStop = false;
            Controls.Add(Player);
        }

        /// <summary>
        /// Creates the window and the WMP control without showing anything on screen
        /// </summary>
        public void Initialize(IntPtr owner)
        {
            Location = new Point(-32000, -32000);
            Size = new Size(16, 9);

            // the ActiveX control is only created along with a shown window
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

        protected override void WndProc(ref Message m)
        {
            // clicks on the video don't activate this window (WMP's child window passes this on to us)
            if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
                return;
            }

            base.WndProc(ref m);
        }
    }
}
