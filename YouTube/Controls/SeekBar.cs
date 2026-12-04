using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace YouTube.Controls
{
    public class SeekEventArgs : EventArgs
    {
        public double Position { get; set; }
    }

    /// <summary>
    /// Player seek bar: a slider that also shows how much is buffered, and reports a seek
    /// only once the user is done (thumb released, or a click on the track).
    /// Value updates from playback are ignored while the user drags the thumb.
    /// </summary>
    public class SeekBar : Slider
    {
        public static readonly DependencyProperty BufferValueProperty =
            DependencyProperty.Register("BufferValue", typeof(double), typeof(SeekBar),
                new PropertyMetadata(0.0, OnBufferChanged));

        private static readonly DependencyPropertyKey BufferFractionPropertyKey =
            DependencyProperty.RegisterReadOnly("BufferFraction", typeof(double), typeof(SeekBar),
                new PropertyMetadata(0.0));

        public static readonly DependencyProperty BufferFractionProperty = BufferFractionPropertyKey.DependencyProperty;

        public double BufferValue
        {
            get { return (double)GetValue(BufferValueProperty); }
            set { SetValue(BufferValueProperty, value); }
        }

        /// <summary>
        /// BufferValue as a fraction of the range, for the template
        /// </summary>
        public double BufferFraction
        {
            get { return (double)GetValue(BufferFractionProperty); }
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

        private static void OnBufferChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((SeekBar)d).UpdateBufferFraction();
        }

        protected override void OnMaximumChanged(double oldMaximum, double newMaximum)
        {
            base.OnMaximumChanged(oldMaximum, newMaximum);
            UpdateBufferFraction();
        }

        private void UpdateBufferFraction()
        {
            var range = Maximum - Minimum;
            var fraction = range > 0 ? (BufferValue - Minimum) / range : 0;
            SetValue(BufferFractionPropertyKey, Math.Max(0, Math.Min(1, fraction)));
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
}
