using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace YouTube.Player
{
    /// <summary>
    /// Keeps the video window (PlayerHostForm) placed over the video area of the main window,
    /// and the overlay windows (header, player controls) over the video, when they have to be on top of it:
    /// in full screen and in the large layout. In the normal layout the controls are part of the main window,
    /// below the video, and no overlay is used.
    ///
    /// Full screen leaves the main window alone: the video area (with its cover screens) moves into a borderless
    /// window covering the monitor, with the video window and the controls overlay on top of it. They're topmost
    /// while the main window is active (over the taskbar), and go behind any other window that gets activated.
    ///
    /// Overlays auto-hide while a video plays, after a few seconds without mouse movement.
    ///
    /// With desktop composition (DWM), the full screen window fades in and out (the video itself isn't
    /// faded: it stays on top, at its place in the main window, while the fade runs), and a cover (the keyboard help, the buffering spinner) can be shown in a transparent window over the
    /// playing video. Without DWM, alpha over the video is slow: full screen switches at once, and covers
    /// are shown in the video area instead of the video.
    /// </summary>
    public class VideoSurface
    {
        private const int AutoHideSeconds = 5;
        private const int FadeMs = 200; // the full screen window fading in or out

        private readonly Window window;
        private readonly PlayerHostForm host;
        private readonly IntPtr windowHandle;

        private FrameworkElement target;
        private Rect lastRect = Rect.Empty;
        private bool hostShown;

        private bool videoVisible, fullscreen, overlayMode;
        private bool overlaysVisible = true; // auto-hide state
        private bool autoHide;
        private bool mouseOverOverlay;
        private bool cursorHidden;
        private readonly DispatcherTimer autoHideTimer;

        private OverlayWindow topOverlay, bottomOverlay;
        private FrameworkElement topContent, bottomContent;
        private Decorator topSlot, bottomSlot;

        // full screen: the window the video area moves into, the slot it comes back to, the monitor it covers
        private OverlayWindow fullscreenWindow;
        private Decorator videoSlot;
        private System.Drawing.Rectangle fullscreenBounds;
        private bool suspendUpdates;

        // the full screen window fading in or out (DWM only)
        private FadeWindow fadeWindow;
        private bool fading;

        // a cover over the playing video (DWM only): filling the video area, or centered at its own size
        private OverlayWindow coverWindow;
        private FrameworkElement coverContent;
        private bool coverFills;

        public VideoSurface(Window window, PlayerHostForm host)
        {
            this.window = window;
            this.host = host;
            windowHandle = new WindowInteropHelper(window).Handle;

            window.LocationChanged += delegate { Update(); };
            window.SizeChanged += delegate { Update(); };
            window.StateChanged += delegate { Update(); };

            HwndSource.FromHwnd(windowHandle).AddHook(WndProc);

            autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(AutoHideSeconds) };
            autoHideTimer.Tick += delegate
            {
                autoHideTimer.Stop();
                if (autoHide && !mouseOverOverlay) SetOverlaysVisible(false);
            };

            host.MouseMoved += delegate { OnMouseActivity(); };

            // full screen windows are on top only while the app is active
            window.Activated += delegate { if (fullscreen) SetFullscreenOnTop(); };
            window.Deactivated += delegate
            {
                // the foreground window is known once the switch is done
                window.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)delegate
                {
                    if (fullscreen && !window.IsActive) PutFullscreenBelow(NativeMethods.GetForegroundWindow());
                });
            };

            // clicking the video while another app is active brings the app back (the video window never activates)
            host.Clicked += delegate { if (fullscreen && !window.IsActive) window.Activate(); };

            // the video window can still take activation in some cases: give it back to the main window
            host.Activated += delegate
            {
                window.Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)delegate { window.Activate(); });
            };
        }

        /// <summary>
        /// Key pressed while an overlay is active (its search box has focus, or it was just clicked)
        /// </summary>
        public event KeyEventHandler OverlayKeyDown;

        /// <summary>
        /// True when the overlays are transparent windows composited by DWM
        /// </summary>
        public bool IsComposited { get; private set; }

        /// <summary>
        /// Element the video is shown over
        /// </summary>
        public FrameworkElement Target
        {
            get { return target; }
            set
            {
                if (target == value) return;

                if (target != null)
                {
                    target.LayoutUpdated -= Target_LayoutUpdated;
                    target.IsVisibleChanged -= Target_IsVisibleChanged;
                }

                target = value;

                if (target != null)
                {
                    target.LayoutUpdated += Target_LayoutUpdated;
                    target.IsVisibleChanged += Target_IsVisibleChanged;
                }

                Update();
            }
        }

        /// <summary>
        /// Whether the video (not a cover screen) should be shown
        /// </summary>
        public bool VideoVisible
        {
            get { return videoVisible; }
            set
            {
                if (videoVisible == value) return;
                videoVisible = value;
                Update();
            }
        }

        /// <summary>
        /// Full screen: the video area covers the monitor of the main window, only the controls overlay is shown
        /// </summary>
        public bool IsFullscreen
        {
            get { return fullscreen; }
        }

        /// <summary>
        /// Moves the content of the video slot (the video area with its cover screens) into a window
        /// covering the monitor of the main window
        /// </summary>
        public void EnterFullscreen(Decorator slot)
        {
            if (fullscreen) return;

            if (fullscreenWindow == null)
            {
                // opaque, non-activating, owned by the main window (no taskbar button, minimized with it)
                fullscreenWindow = new OverlayWindow(false, windowHandle);
                fullscreenWindow.FontFamily = window.FontFamily;
                fullscreenWindow.FontSize = window.FontSize;
            }

            fullscreen = true;
            videoSlot = slot;

            MoveVideoArea(delegate
            {
                var content = slot.Child;
                slot.Child = null;
                fullscreenWindow.Content = content;

                fullscreenBounds = System.Drawing.Rectangle.Empty;
                PlaceFullscreenWindow();
                SetFullscreenOnTop();

                fullscreenWindow.UpdateLayout();
            });
        }

        public void ExitFullscreen()
        {
            if (!fullscreen) return;
            fullscreen = false;

            MoveVideoArea(delegate
            {
                // back to the normal z-order: just above the main window, as owned windows
                SetZOrder(host.Handle, NativeMethods.HWND_NOTOPMOST);

                var content = (UIElement)fullscreenWindow.Content;
                fullscreenWindow.Content = null;
                fullscreenWindow.HideOverlay(false);
                SetZOrder(fullscreenWindow.Handle, NativeMethods.HWND_NOTOPMOST);

                videoSlot.Child = content;
                videoSlot = null;

                window.UpdateLayout();
            });
        }

        // While the video area moves between windows, its position is stale until the new window's layout pass
        // (the old size at the new place): nothing is placed until then. The overlays are hidden meanwhile and
        // shown again in place: a shown layered WPF window moved off the screen makes WPF's render thread fail
        // (UCEERR_RENDERTHREADFAILURE), which crashes the app.
        private void MoveVideoArea(Action move)
        {
            if (topOverlay != null)
            {
                topOverlay.HideOverlay(false);
                bottomOverlay.HideOverlay(false);
            }

            if (coverWindow != null) coverWindow.HideOverlay(false);

            suspendUpdates = true;
            try
            {
                move();
            }
            finally
            {
                suspendUpdates = false;
            }

            Update();
        }

        // covers the monitor the main window is on (again, if it was moved to another one)
        private void PlaceFullscreenWindow()
        {
            var bounds = System.Windows.Forms.Screen.FromHandle(windowHandle).Bounds;
            if (bounds == fullscreenBounds) return;

            fullscreenBounds = bounds;
            fullscreenWindow.ShowAt(bounds.X, bounds.Y, bounds.Width, bounds.Height, false);
        }

        // over all windows (and the taskbar): the full screen window, the video window over it,
        // then the overlays (owned by the video window, they follow it)
        private void SetFullscreenOnTop()
        {
            SetZOrder(fullscreenWindow.Handle, NativeMethods.HWND_TOPMOST);
            SetZOrder(host.Handle, NativeMethods.HWND_TOPMOST);
        }

        // another window was activated: the full screen windows go right below it (no longer topmost)
        private void PutFullscreenBelow(IntPtr foreground)
        {
            if (foreground == IntPtr.Zero || foreground == windowHandle || IsOwnWindow(foreground)) return;

            SetZOrder(host.Handle, foreground);
            SetZOrder(fullscreenWindow.Handle, host.Handle);
        }

        private bool IsOwnWindow(IntPtr handle)
        {
            return handle == host.Handle
                || (fullscreenWindow != null && handle == fullscreenWindow.Handle)
                || (topOverlay != null && (handle == topOverlay.Handle || handle == bottomOverlay.Handle));
        }

        /// <summary>
        /// Enters or leaves full screen. With DWM, the full screen window fades in or out over the main window,
        /// and the video doesn't: it stays on top, in the main window, while the fade runs. Entering, it moves
        /// to full screen after the fade; leaving, it's back in the main window before it.
        /// At once without DWM (as before), and nothing while a fade runs.
        /// Changed is called right after the video area moved (to lay it out for its new place).
        /// </summary>
        public void ToggleFullscreen(Decorator slot, Action changed)
        {
            if (fading) return;

            if (!NativeMethods.IsCompositionEnabled())
            {
                if (fullscreen) ExitFullscreen(); else EnterFullscreen(slot);
                changed();
                return;
            }

            // the fade is a plain black window standing in for the full screen window (which is black, its
            // content moves in after the fade): its alpha is one value DWM applies, nothing is redrawn
            if (fadeWindow == null)
            {
                fadeWindow = new FadeWindow();
                fadeWindow.SetAlpha(0);
                fadeWindow.Show();
                NativeMethods.SetOwner(fadeWindow.Handle, windowHandle);
                fadeWindow.HideFade();
            }

            fading = true;
            var monitor = System.Windows.Forms.Screen.FromHandle(windowHandle).Bounds;

            if (!fullscreen)
            {
                fadeWindow.Cover(monitor.X, monitor.Y, monitor.Width, monitor.Height, 0);
                SetZOrder(host.Handle, NativeMethods.HWND_TOPMOST); // the video (and its overlays) over the fade

                Animate(0, 1, FadeMs, delegate
                {
                    EnterFullscreen(slot);
                    changed();

                    // the fade stays over the full screen window until it has drawn
                    SetZOrder(fadeWindow.Handle, NativeMethods.HWND_TOPMOST);
                    SetZOrder(host.Handle, NativeMethods.HWND_TOPMOST);
                    window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, (Action)delegate
                    {
                        fadeWindow.HideFade();
                        fading = false;
                    });
                });
            }
            else
            {
                // black, where the full screen window is
                fadeWindow.Cover(monitor.X, monitor.Y, monitor.Width, monitor.Height, 1);

                ExitFullscreen();
                changed();
                SetZOrder(host.Handle, NativeMethods.HWND_TOPMOST); // back in the main window, over the fade

                Animate(1, 0, FadeMs, delegate
                {
                    fadeWindow.HideFade();
                    SetZOrder(host.Handle, NativeMethods.HWND_NOTOPMOST);
                    fading = false;
                });
            }
        }

        // the fade window's alpha from one value to another
        private void Animate(double from, double to, int durationMs, Action done)
        {
            var clock = Stopwatch.StartNew();
            var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            timer.Tick += delegate
            {
                var progress = Math.Min(1, clock.ElapsedMilliseconds / (double)durationMs);
                fadeWindow.SetAlpha(from + (to - from) * progress);
                if (progress < 1) return;

                timer.Stop();
                done();
            };
            fadeWindow.SetAlpha(from);
            timer.Start();
        }

        private static void SetZOrder(IntPtr handle, IntPtr insertAfter)
        {
            NativeMethods.SetWindowPos(handle, insertAfter, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        /// <summary>
        /// True if a cover can be shown over the playing video (DWM composites it); otherwise covers have
        /// to be shown in the video area, instead of the video
        /// </summary>
        public bool CanCoverVideo
        {
            get { return NativeMethods.IsCompositionEnabled(); }
        }

        /// <summary>
        /// DWM was turned on or off: CanCoverVideo changed
        /// </summary>
        public event EventHandler CompositionChanged;

        /// <summary>
        /// Shows content over the video (when it's shown), in a transparent window: filling the video area,
        /// or centered at the content's own size (Width and Height). Null removes it.
        /// Only when CanCoverVideo.
        /// </summary>
        public void SetVideoCover(FrameworkElement content, bool fill)
        {
            if (content == coverContent && fill == coverFills) return;

            if (content != null && coverWindow == null)
            {
                coverWindow = new OverlayWindow(true, host.Handle);
                coverWindow.FontFamily = window.FontFamily;
                coverWindow.FontSize = window.FontSize;
            }

            if (coverWindow != null)
            {
                if (content == null || !coverWindow.IsTransparent) coverWindow.HideOverlay(false);
                coverWindow.Content = content;
            }

            coverContent = content;
            coverFills = fill;
            Update();
        }

        /// <summary>
        /// Overlay mode (large layout and full screen): the header and controls are moved from their
        /// slots in the main window into overlay windows over the video
        /// </summary>
        public bool OverlayMode
        {
            get { return overlayMode; }
        }

        /// <summary>
        /// Hide the overlays after a while without mouse movement (while a video plays)
        /// </summary>
        public bool AutoHide
        {
            get { return autoHide; }
            set
            {
                autoHide = value;
                if (!autoHide)
                    SetOverlaysVisible(true);
                else
                    RestartAutoHide();
            }
        }

        public event EventHandler OverlaysVisibleChanged;

        public bool OverlaysVisible
        {
            get { return overlaysVisible; }
        }

        /// <summary>
        /// Moves the header and controls into overlay windows. The slots are where they're put back.
        /// </summary>
        public void EnterOverlayMode(Decorator headerSlot, Decorator controlsSlot)
        {
            if (overlayMode && headerSlot == topSlot) return;

            // the header joins or leaves the overlays
            if (overlayMode) ExitOverlayMode();

            // creating the windows runs layout passes, which call Update: overlay mode starts once they exist
            EnsureOverlays();

            overlayMode = true;
            topSlot = headerSlot;
            bottomSlot = controlsSlot;

            // no header slot: the header stays in the main window (full screen from the normal layout)
            if (topSlot != null)
            {
                topContent = (FrameworkElement)topSlot.Child;
                topSlot.Child = null;
                topOverlay.Content = topContent;
            }

            bottomContent = (FrameworkElement)bottomSlot.Child;
            bottomSlot.Child = null;
            bottomOverlay.Content = bottomContent;

            overlaysVisible = true;
            Update();
            RestartAutoHide();
        }

        public void ExitOverlayMode()
        {
            if (!overlayMode) return;
            overlayMode = false;

            // typing in the header's search box: the main window takes over
            var wasActive = topOverlay.IsActive || bottomOverlay.IsActive;

            topOverlay.HideOverlay(false);
            bottomOverlay.HideOverlay(false);

            if (topSlot != null)
            {
                topOverlay.Content = null;
                topSlot.Child = topContent;
            }

            bottomOverlay.Content = null;
            bottomSlot.Child = bottomContent;

            topContent = bottomContent = null;
            topSlot = bottomSlot = null;

            autoHideTimer.Stop();
            ShowCursor();
            overlaysVisible = true;

            Update();

            if (wasActive) window.Activate();
        }

        /// <summary>
        /// Mouse movement or a key press: show the overlays again and restart the auto-hide countdown
        /// </summary>
        public void OnUserActivity()
        {
            if (!overlayMode) return;

            SetOverlaysVisible(true);
            RestartAutoHide();
        }

        /// <summary>
        /// Mouse movement over the video or overlays. Windows also sends mouse moves when windows appear,
        /// disappear or move under a still cursor (as the overlays do), those don't count.
        /// </summary>
        public void OnMouseActivity()
        {
            var position = System.Windows.Forms.Cursor.Position;
            if (position == lastCursorPosition) return;

            lastCursorPosition = position;
            OnUserActivity();
        }

        private System.Drawing.Point lastCursorPosition;

        private void RestartAutoHide()
        {
            autoHideTimer.Stop();
            if (autoHide && overlayMode) autoHideTimer.Start();
        }

        private void SetOverlaysVisible(bool visible)
        {
            if (overlaysVisible == visible) return;
            overlaysVisible = visible;

            if (visible) ShowCursor(); else HideCursor();

            Update();

            if (OverlaysVisibleChanged != null)
                OverlaysVisibleChanged(this, EventArgs.Empty);
        }

        private void HideCursor()
        {
            if (cursorHidden) return;
            cursorHidden = true;
            System.Windows.Forms.Cursor.Hide();
        }

        private void ShowCursor()
        {
            if (!cursorHidden) return;
            cursorHidden = false;
            System.Windows.Forms.Cursor.Show();
        }

        private void EnsureOverlays()
        {
            var composited = NativeMethods.IsCompositionEnabled();

            if (topOverlay != null && composited == IsComposited) return;

            // DWM was turned on or off: windows are created anew, transparency can't change on a shown window
            object top = null, bottom = null;
            if (topOverlay != null)
            {
                top = topOverlay.Content;
                bottom = bottomOverlay.Content;
                topOverlay.Content = bottomOverlay.Content = null;
                topOverlay.Close();
                bottomOverlay.Close();
                topOverlay = bottomOverlay = null;
            }

            IsComposited = composited;

            topOverlay = CreateOverlay();
            bottomOverlay = CreateOverlay();
            topOverlay.Content = top;
            bottomOverlay.Content = bottom;
        }

        private OverlayWindow CreateOverlay()
        {
            var overlay = new OverlayWindow(IsComposited, host.Handle);

            overlay.MouseEnter += delegate
            {
                mouseOverOverlay = true;
                OnMouseActivity();
            };
            overlay.MouseLeave += delegate
            {
                mouseOverOverlay = false;
                RestartAutoHide();
            };

            // the overlays don't take activation, except to type in the search box of the header
            // a click anywhere else gives the keyboard back to the main window (the player shortcuts)
            overlay.PreviewMouseDown += (s, e) =>
            {
                if (FindAncestor<System.Windows.Controls.Primitives.TextBoxBase>(e.OriginalSource as DependencyObject) != null)
                    overlay.Activate();
                else if (overlay.IsActive)
                    window.Activate();
            };
            overlay.PreviewKeyDown += (s, e) =>
            {
                if (MainWindow.IsEditingText(Keyboard.FocusedElement) && e.Key != Key.F11)
                    return;

                if (OverlayKeyDown != null) OverlayKeyDown(s, e);
            };

            return overlay;
        }

        private static T FindAncestor<T>(DependencyObject element) where T : DependencyObject
        {
            while (element != null && !(element is T))
                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

            return (T)element;
        }

        private void Target_LayoutUpdated(object sender, EventArgs e)
        {
            Update();
        }

        private void Target_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Update();
        }

        /// <summary>
        /// Places (or hides) the video window and the overlays
        /// </summary>
        public void Update()
        {
            if (host.IsDisposed || suspendUpdates) return;

            if (fullscreen) PlaceFullscreenWindow();

            Rect rect;
            var available = GetVideoRect(out rect);

            // video window
            if (available && videoVisible)
            {
                if (!hostShown || rect != lastRect)
                {
                    NativeMethods.Show(host.Handle, (int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height);
                    hostShown = true;
                    lastRect = rect;
                }
            }
            else if (hostShown)
            {
                NativeMethods.Hide(host.Handle);
                hostShown = false;
                lastRect = Rect.Empty;
            }

            UpdateCover(available && videoVisible, rect);

            if (!overlayMode || topOverlay == null || bottomOverlay == null) return;

            // overlays: at the top and bottom of the video area, over the video or the cover screen
            if (available && overlaysVisible)
            {
                var scale = GetDpiScale();

                if (!fullscreen && topContent != null)
                {
                    var height = (int)Math.Round(MeasureHeight(topContent) * scale);
                    topOverlay.ShowAt((int)rect.X, (int)rect.Y, (int)rect.Width, height, true);
                }
                else
                {
                    topOverlay.HideOverlay(false);
                }

                if (bottomContent != null)
                {
                    var height = (int)Math.Round(MeasureHeight(bottomContent) * scale);
                    bottomOverlay.ShowAt((int)rect.X, (int)(rect.Bottom - height), (int)rect.Width, height, true);
                }
            }
            else
            {
                topOverlay.HideOverlay(available);
                bottomOverlay.HideOverlay(available);
            }
        }

        private void UpdateCover(bool show, Rect rect)
        {
            if (coverWindow == null) return;

            if (!show || coverContent == null || !coverWindow.IsTransparent || !NativeMethods.IsCompositionEnabled())
            {
                coverWindow.HideOverlay(false);
                return;
            }

            var wasShown = coverWindow.IsShown;

            if (coverFills)
            {
                coverWindow.ShowAt((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height, true);
            }
            else
            {
                // only as large as the content: an animation in it redraws a small window
                var scale = GetDpiScale();
                var width = (int)Math.Round(coverContent.Width * scale);
                var height = (int)Math.Round(coverContent.Height * scale);
                coverWindow.ShowAt((int)(rect.X + (rect.Width - width) / 2), (int)(rect.Y + (rect.Height - height) / 2),
                    width, height, true);
            }

            // under the header and controls overlays
            if (!wasShown && topOverlay != null)
            {
                SetZOrder(topOverlay.Handle, NativeMethods.HWND_TOP);
                SetZOrder(bottomOverlay.Handle, NativeMethods.HWND_TOP);
            }
        }

        // header and controls have a fixed height; measuring here (from LayoutUpdated) could loop
        private static double MeasureHeight(FrameworkElement element)
        {
            var height = !double.IsNaN(element.Height) ? element.Height : element.ActualHeight;

            var scale = element.LayoutTransform as ScaleTransform;
            return scale != null ? height * scale.ScaleY : height;
        }

        private double GetDpiScale()
        {
            var source = PresentationSource.FromVisual(window);
            return source != null && source.CompositionTarget != null
                ? source.CompositionTarget.TransformToDevice.M22
                : 1;
        }

        // video area in screen pixels
        private bool GetVideoRect(out Rect rect)
        {
            rect = Rect.Empty;

            if (window.WindowState == WindowState.Minimized || !window.IsVisible)
                return false;

            if (target == null || !target.IsVisible || target.ActualWidth < 1 || target.ActualHeight < 1)
                return false;

            if (PresentationSource.FromVisual(target) == null)
                return false;

            // PointToScreen gives device pixels
            var topLeft = target.PointToScreen(new Point(0, 0));
            var bottomRight = target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight));

            rect = new Rect(
                new Point(Math.Round(topLeft.X), Math.Round(topLeft.Y)),
                new Point(Math.Round(bottomRight.X), Math.Round(bottomRight.Y)));

            return rect.Width >= 1 && rect.Height >= 1;
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_DWMCOMPOSITIONCHANGED)
            {
                window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, (Action)delegate
                {
                    // recreate the overlays for the new mode
                    if (topOverlay != null) EnsureOverlays();
                    Update();

                    if (CompositionChanged != null) CompositionChanged(this, EventArgs.Empty);
                });
            }

            return IntPtr.Zero;
        }

        public void Close()
        {
            autoHideTimer.Stop();
            ShowCursor();

            if (overlayMode) ExitOverlayMode();
            if (fullscreen) ExitFullscreen();

            if (topOverlay != null)
            {
                topOverlay.Close();
                bottomOverlay.Close();
            }

            if (coverWindow != null)
            {
                coverWindow.Content = null;
                coverWindow.Close();
            }

            if (fadeWindow != null) fadeWindow.Dispose();
        }
    }
}
