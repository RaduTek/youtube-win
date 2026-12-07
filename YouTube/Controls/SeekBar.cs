using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using YouTube.Streaming;

namespace YouTube.Controls
{
    public class SeekEventArgs : EventArgs
    {
        public double Position { get; set; }
    }

    /// <summary>
    /// Player seek bar: a slider that also shows which parts of the video are downloaded, and reports a seek
    /// only once the user is done (thumb released, or a click on the track).
    /// Value updates from playback are ignored while the user drags the thumb.
    /// </summary>
    public class SeekBar : Slider
    {
        public static readonly DependencyProperty BufferRangesProperty =
            DependencyProperty.Register("BufferRanges", typeof(IList<Range<double>>), typeof(SeekBar),
                new PropertyMetadata(null));

        /// <summary>
        /// Downloaded parts, in the units of Value (seconds)
        /// </summary>
        public IList<Range<double>> BufferRanges
        {
            get { return (IList<Range<double>>)GetValue(BufferRangesProperty); }
            set { SetValue(BufferRangesProperty, value); }
        }

        public event EventHandler<SeekEventArgs> SeekFinished;

        public bool IsSeeking { get; private set; }

        public SeekBar()
        {
            IsMoveToPointEnabled = true;
            Focusable = false;
        }

        /// <summary>
        /// Sets the position from playback, unless the user is dragging the thumb
        /// </summary>
        public void SetPosition(double value)
        {
            if (!IsSeeking)
                Value = Math.Max(Minimum, Math.Min(Maximum, value));
        }

        protected override void OnThumbDragStarted(DragStartedEventArgs e)
        {
            IsSeeking = true;
            base.OnThumbDragStarted(e);
        }

        protected override void OnThumbDragCompleted(DragCompletedEventArgs e)
        {
            base.OnThumbDragCompleted(e);
            IsSeeking = false;
            OnSeekFinished();
        }

        protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseLeftButtonUp(e);

            // click on the track (move to point), a thumb drag ends in OnThumbDragCompleted
            if (!IsSeeking && IsEnabled)
                Dispatcher.BeginInvoke(new Action(OnSeekFinished));
        }

        private void OnSeekFinished()
        {
            if (SeekFinished != null)
                SeekFinished(this, new SeekEventArgs { Position = Value });
        }
    }

    /// <summary>
    /// Draws the downloaded ranges of a seek bar, as parts of its width
    /// </summary>
    public class SeekBufferBar : FrameworkElement
    {
        public static readonly DependencyProperty RangesProperty =
            DependencyProperty.Register("Ranges", typeof(IList<Range<double>>), typeof(SeekBufferBar),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty MinimumProperty =
            DependencyProperty.Register("Minimum", typeof(double), typeof(SeekBufferBar),
                new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty MaximumProperty =
            DependencyProperty.Register("Maximum", typeof(double), typeof(SeekBufferBar),
                new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty FillProperty =
            DependencyProperty.Register("Fill", typeof(Brush), typeof(SeekBufferBar),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public IList<Range<double>> Ranges
        {
            get { return (IList<Range<double>>)GetValue(RangesProperty); }
            set { SetValue(RangesProperty, value); }
        }

        public double Minimum
        {
            get { return (double)GetValue(MinimumProperty); }
            set { SetValue(MinimumProperty, value); }
        }

        public double Maximum
        {
            get { return (double)GetValue(MaximumProperty); }
            set { SetValue(MaximumProperty, value); }
        }

        public Brush Fill
        {
            get { return (Brush)GetValue(FillProperty); }
            set { SetValue(FillProperty, value); }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var ranges = Ranges;
            var range = Maximum - Minimum;
            var width = ActualWidth;

            if (ranges == null || Fill == null || range <= 0 || width <= 0) return;

            foreach (var part in ranges)
            {
                var start = Math.Max(0, Math.Min(1, (part.Start - Minimum) / range)) * width;
                var end = Math.Max(0, Math.Min(1, (part.End - Minimum) / range)) * width;

                // whole pixels, so neighbouring ranges don't show seams
                start = Math.Floor(start);
                end = Math.Ceiling(end);

                if (end > start) dc.DrawRectangle(Fill, null, new Rect(start, 0, end - start, ActualHeight));
            }
        }
    }
}
