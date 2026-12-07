using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace YouTube.Player
{
    /// <summary>
    /// Borderless window shown over the video (player controls, header in the large layout).
    ///
    /// With desktop composition (DWM) on, it's a transparent (layered) window that fades in and out,
    /// as DWM composites it over the video. Without DWM, layered windows over the video are slow and
    /// flicker, so it's a plain opaque window, shown and hidden at once, without any alpha.
    ///
    /// It never takes activation, so keyboard input stays with the main window.
    /// </summary>
    public class OverlayWindow : Window
    {
        private const double FadeMs = 200;

        private bool shown;
        private Int32Rect lastRect;

        public bool IsTransparent { get; private set; }

        public IntPtr Handle { get; private set; }

        public OverlayWindow(bool transparent, IntPtr owner)
        {
            IsTransparent = transparent;

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            AllowsTransparency = transparent;
            Background = transparent ? Brushes.Transparent : Brushes.Black;
            FontFamily = new FontFamily("Arial");
            FontSize = 11;
            Width = Height = 1;
            Left = Top = -32000;

            new WindowInteropHelper(this).Owner = owner;

            SourceInitialized += delegate
            {
                Handle = new WindowInteropHelper(this).Handle;
                NativeMethods.MakeNonActivating(Handle);
                HwndSource.FromHwnd(Handle).AddHook(WndProc);
            };

            // creates the window, it stays hidden until positioned
            Show();
            NativeMethods.Hide(Handle);
        }

        /// <summary>
        /// Shows the window at a position, in device pixels
        /// </summary>
        public void ShowAt(int x, int y, int width, int height, bool fade)
        {
            var rect = new Int32Rect(x, y, width, height);

            // called on every layout pass of the main window, only move when needed
            if (shown && rect.Equals(lastRect)) return;
            lastRect = rect;

            NativeMethods.Show(Handle, x, y, width, height);

            if (!shown)
            {
                shown = true;

                if (IsTransparent && fade)
                {
                    BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(FadeMs)));
                }
                else
                {
                    BeginAnimation(OpacityProperty, null);
                    Opacity = 1;
                }
            }
        }

        public void HideOverlay(bool fade)
        {
            if (!shown) return;
            shown = false;

            if (IsTransparent && fade)
            {
                var animation = new DoubleAnimation(0, TimeSpan.FromMilliseconds(FadeMs));
                animation.Completed += delegate
                {
                    if (!shown) NativeMethods.Hide(Handle);
                };
                BeginAnimation(OpacityProperty, animation);
            }
            else
            {
                NativeMethods.Hide(Handle);
            }
        }

        public bool IsShown
        {
            get { return shown; }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_MOUSEACTIVATE)
            {
                handled = true;
                return (IntPtr)NativeMethods.MA_NOACTIVATE;
            }

            return IntPtr.Zero;
        }
    }
}
