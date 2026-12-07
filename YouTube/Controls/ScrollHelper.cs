using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace YouTube.Controls
{
    /// <summary>
    /// Pixel mouse wheel scrolling and touch panning with inertia for every ScrollViewer of the app.
    ///
    /// .NET 3.5 has neither: the wheel jumps by whole items in virtualized lists, and touch only
    /// arrives as stylus input that WPF turns into mouse clicks and drags. Here a touch drag that moves vertically
    /// becomes panning: the emulated mouse button press is cancelled (so nothing gets clicked), the content follows
    /// the finger and keeps moving with decreasing speed after it's lifted. Taps still click as usual.
    ///
    /// Only pixel-scrolled ScrollViewers are handled (CanContentScroll = false); the others keep the default behavior.
    /// </summary>
    public static class ScrollHelper
    {
        private const double WheelStep = 48; // DIPs per wheel notch (3 lines)
        private const double PanThreshold = 10; // DIPs the finger moves before a touch becomes panning
        private const double InertiaTime = 0.33; // seconds for the inertia speed to drop to ~37%
        private const double MinInertiaSpeed = 20; // DIPs per second, below which inertia stops
        private const double MaxInertiaSpeed = 6000;

        private static bool registered;

        /// <summary>
        /// Set on elements that are dragged themselves (a touch that starts on them doesn't pan)
        /// </summary>
        public static readonly DependencyProperty NoPanProperty =
            DependencyProperty.RegisterAttached("NoPan", typeof(bool), typeof(ScrollHelper), new PropertyMetadata(false));

        public static bool GetNoPan(DependencyObject element)
        {
            return (bool)element.GetValue(NoPanProperty);
        }

        public static void SetNoPan(DependencyObject element, bool value)
        {
            element.SetValue(NoPanProperty, value);
        }

        private static bool IsNoPan(DependencyObject element)
        {
            while (element != null)
            {
                if (GetNoPan(element)) return true;
                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }

            return false;
        }

        /// <summary>
        /// Registers the handlers for all windows and scroll viewers; call once at startup
        /// </summary>
        public static void Register()
        {
            if (registered) return;
            registered = true;

            EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent,
                new MouseWheelEventHandler(ScrollViewer_MouseWheel), true);

            EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewStylusDownEvent,
                new StylusDownEventHandler(Window_PreviewStylusDown));
            EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewStylusMoveEvent,
                new StylusEventHandler(Window_PreviewStylusMove));
            EventManager.RegisterClassHandler(typeof(Window), UIElement.PreviewStylusUpEvent,
                new StylusEventHandler(Window_PreviewStylusUp));

            // flicks (pen gestures, also made by fast touch drags on Windows 7) would swallow the panning moves
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler(delegate(object sender, RoutedEventArgs e)
                {
                    Stylus.SetIsFlicksEnabled((Window)sender, false);
                }));
        }

        #region Scrolling

        private static double Clamp(ScrollViewer viewer, double offset)
        {
            return Math.Max(0, Math.Min(viewer.ScrollableHeight, offset));
        }

        private static bool CanScroll(ScrollViewer viewer)
        {
            return viewer != null && !viewer.CanContentScroll && viewer.ScrollableHeight > 0
                && viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled;
        }

        // The innermost ScrollViewer around an element that can scroll vertically
        private static ScrollViewer FindScrollViewer(DependencyObject element)
        {
            while (element != null)
            {
                var viewer = element as ScrollViewer;
                if (viewer != null && CanScroll(viewer)) return viewer;

                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }

            return null;
        }

        // The innermost ScrollViewer around an element that has anything to scroll, in any mode
        private static ScrollViewer FindScrollable(DependencyObject element)
        {
            while (element != null)
            {
                var viewer = element as ScrollViewer;
                if (viewer != null && viewer.ScrollableHeight > 0
                    && viewer.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                    return viewer;

                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }

            return null;
        }

        private static bool IsInside<T>(DependencyObject element) where T : DependencyObject
        {
            while (element != null)
            {
                if (element is T) return true;
                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }

            return false;
        }

        #endregion

        #region Mouse wheel

        private static void ScrollViewer_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            // runs for every ScrollViewer the event bubbles through, also when handled already: the innermost
            // one that can scroll takes it (a viewer that can't scroll, like a TextBox's, would otherwise keep the wheel)
            var viewer = (ScrollViewer)sender;
            if (FindScrollable(e.OriginalSource as DependencyObject) != viewer || !CanScroll(viewer)) return;

            // no animation or inertia for the wheel: it stops a fling and moves right away
            Animation.For(viewer).Stop();
            viewer.ScrollToVerticalOffset(Clamp(viewer, viewer.VerticalOffset - e.Delta / 120.0 * WheelStep));

            e.Handled = true;
        }

        #endregion

        #region Touch

        // the touch being tracked (one at a time)
        private static StylusDevice touchDevice;
        private static ScrollViewer touchViewer;
        private static Point touchStart;
        private static double touchStartOffset;
        private static bool panning;
        private static readonly List<KeyValuePair<int, double>> samples = new List<KeyValuePair<int, double>>(); // time, position

        private static bool IsTouch(StylusEventArgs e)
        {
            return e.StylusDevice != null && e.StylusDevice.TabletDevice != null
                && e.StylusDevice.TabletDevice.Type == TabletDeviceType.Touch;
        }

        private static void Window_PreviewStylusDown(object sender, StylusDownEventArgs e)
        {
            if (!IsTouch(e) || touchDevice != null) return;

            var source = e.OriginalSource as DependencyObject;

            // controls that are dragged themselves
            if (IsInside<Slider>(source) || IsInside<ScrollBar>(source) || IsNoPan(source)) return;

            var viewer = FindScrollViewer(source);
            if (viewer == null) return;

            // a touch stops the content moving (a tap on moving content only stops it)
            Animation.For(viewer).Stop();

            touchDevice = e.StylusDevice;
            touchViewer = viewer;
            touchStart = e.GetPosition(viewer);
            touchStartOffset = viewer.VerticalOffset;
            panning = false;
            samples.Clear();
        }

        private static void Window_PreviewStylusMove(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice != touchDevice || touchViewer == null) return;

            var position = e.GetPosition(touchViewer);
            var dy = position.Y - touchStart.Y;

            if (!panning)
            {
                var dx = position.X - touchStart.X;
                if (Math.Abs(dy) < PanThreshold || Math.Abs(dy) < Math.Abs(dx)) return;

                // panning: cancel the emulated mouse press, so the button or item under the finger isn't clicked
                panning = true;
                if (Mouse.Captured != null) Mouse.Capture(null);
                touchDevice.Capture(touchViewer);

                // start from here, so the content doesn't jump by the threshold
                touchStart = position;
                dy = 0;
            }

            touchViewer.ScrollToVerticalOffset(Clamp(touchViewer, touchStartOffset - dy));
            AddSample(e.Timestamp, position.Y);

            e.Handled = true; // no emulated mouse moves (e.g. text selection, drag and drop)
        }

        private static void Window_PreviewStylusUp(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice != touchDevice) return;

            var viewer = touchViewer;
            var wasPanning = panning;

            touchDevice = null;
            touchViewer = null;
            panning = false;

            if (!wasPanning || viewer == null) return;

            AddSample(e.Timestamp, e.GetPosition(viewer).Y);

            // keep going at the speed the finger had when lifted
            var speed = GetSpeed();
            if (Math.Abs(speed) > MinInertiaSpeed)
                Animation.For(viewer).Fling(-Math.Max(-MaxInertiaSpeed, Math.Min(MaxInertiaSpeed, speed)));

            // The emulated mouse up must still happen: if it's swallowed, WPF keeps thinking the left button is down
            // and the next tap (its press and release) is lost. The viewer has the capture, so the release goes to it
            // and nothing under the finger is clicked. The capture is let go after the mouse up was delivered.
            var device = e.StylusDevice;
            viewer.Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)delegate
            {
                device.Capture(null);
            });
        }

        private static void AddSample(int timestamp, double y)
        {
            samples.Add(new KeyValuePair<int, double>(timestamp, y));

            // only the last 100 ms count for the speed
            while (samples.Count > 2 && timestamp - samples[0].Key > 100)
                samples.RemoveAt(0);
        }

        // DIPs per second of the finger over the last samples
        private static double GetSpeed()
        {
            if (samples.Count < 2) return 0;

            var first = samples[0];
            var last = samples[samples.Count - 1];
            var ms = last.Key - first.Key;

            return ms > 0 ? (last.Value - first.Value) * 1000.0 / ms : 0;
        }

        #endregion

        #region Animation

        /// <summary>
        /// Moves the offset of a ScrollViewer every frame with decreasing speed (touch inertia)
        /// </summary>
        private class Animation
        {
            private static readonly Dictionary<ScrollViewer, Animation> running = new Dictionary<ScrollViewer, Animation>();

            private readonly ScrollViewer viewer;
            private double speed; // DIPs per second
            private double position; // fractional offset
            private DateTime last;

            private Animation(ScrollViewer viewer)
            {
                this.viewer = viewer;
            }

            public static Animation For(ScrollViewer viewer)
            {
                Animation animation;
                return running.TryGetValue(viewer, out animation) ? animation : new Animation(viewer);
            }

            public void Fling(double initialSpeed)
            {
                speed = initialSpeed;
                position = viewer.VerticalOffset;
                Start();
            }

            public void Stop()
            {
                if (!running.Remove(viewer)) return;

                if (running.Count == 0)
                    CompositionTarget.Rendering -= OnRendering;
            }

            private void Start()
            {
                last = DateTime.Now;

                if (running.ContainsKey(viewer)) return;

                if (running.Count == 0)
                    CompositionTarget.Rendering += OnRendering;

                running[viewer] = this;
            }

            private static void OnRendering(object sender, EventArgs e)
            {
                foreach (var animation in new List<Animation>(running.Values))
                    animation.Step();
            }

            private void Step()
            {
                var now = DateTime.Now;
                var dt = Math.Min(0.1, (now - last).TotalSeconds);
                last = now;

                // hidden (view switched): stop
                if (!viewer.IsVisible)
                {
                    Stop();
                    return;
                }

                position += speed * dt;
                speed *= Math.Exp(-dt / InertiaTime);

                var clamped = Clamp(viewer, position);
                viewer.ScrollToVerticalOffset(clamped);

                if (Math.Abs(speed) < MinInertiaSpeed || clamped != position)
                    Stop();
            }
        }

        #endregion
    }
}
