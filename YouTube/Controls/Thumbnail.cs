using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace YouTube.Controls
{
    /// <summary>
    /// Video thumbnail image, loaded in the background through ThumbnailLoader
    /// </summary>
    public class Thumbnail : Image
    {
        public static readonly DependencyProperty VideoIdProperty =
            DependencyProperty.Register("VideoId", typeof(string), typeof(Thumbnail),
                new PropertyMetadata(null, OnSourceChanged));

        // an image URL instead of a video id (channel avatars, playlist thumbnails)
        public static readonly DependencyProperty UrlProperty =
            DependencyProperty.Register("Url", typeof(string), typeof(Thumbnail),
                new PropertyMetadata(null, OnSourceChanged));

        public static readonly DependencyProperty HighQualityProperty =
            DependencyProperty.Register("HighQuality", typeof(bool), typeof(Thumbnail),
                new PropertyMetadata(false, OnSourceChanged));

        public static readonly DependencyProperty DecodeWidthProperty =
            DependencyProperty.Register("DecodeWidth", typeof(int), typeof(Thumbnail),
                new PropertyMetadata(0, OnSourceChanged));

        public string VideoId
        {
            get { return (string)GetValue(VideoIdProperty); }
            set { SetValue(VideoIdProperty, value); }
        }

        public string Url
        {
            get { return (string)GetValue(UrlProperty); }
            set { SetValue(UrlProperty, value); }
        }

        public bool HighQuality
        {
            get { return (bool)GetValue(HighQualityProperty); }
            set { SetValue(HighQualityProperty, value); }
        }

        /// <summary>
        /// Width to decode the image at, in pixels (0 = full size)
        /// </summary>
        public int DecodeWidth
        {
            get { return (int)GetValue(DecodeWidthProperty); }
            set { SetValue(DecodeWidthProperty, value); }
        }

        private ScrollViewer scrollViewer; // list the thumbnail is in, if any
        private bool requested; // the current image was asked for

        public Thumbnail()
        {
            // fills the clip box of its parent and is centered in it: the 4:3 source images
            // (with black bars above and below the actual 16:9 picture) are shown as 16:9
            Stretch = Stretch.UniformToFill;
            HorizontalAlignment = HorizontalAlignment.Center;
            VerticalAlignment = VerticalAlignment.Center;

            Loaded += Thumbnail_Loaded;
            Unloaded += Thumbnail_Unloaded;
        }

        private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var thumbnail = (Thumbnail)d;
            thumbnail.Source = null;
            thumbnail.requested = false;
            thumbnail.RequestIfVisible();
        }

        private void Thumbnail_Loaded(object sender, RoutedEventArgs e)
        {
            scrollViewer = FindScrollViewer(this);
            if (scrollViewer != null)
                scrollViewer.ScrollChanged += ScrollViewer_ScrollChanged;

            RequestIfVisible();
        }

        private void Thumbnail_Unloaded(object sender, RoutedEventArgs e)
        {
            if (scrollViewer != null)
                scrollViewer.ScrollChanged -= ScrollViewer_ScrollChanged;
            scrollViewer = null;
        }

        private void ScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            RequestIfVisible();
        }

        private static ScrollViewer FindScrollViewer(DependencyObject element)
        {
            for (element = VisualTreeHelper.GetParent(element); element != null; element = VisualTreeHelper.GetParent(element))
            {
                var viewer = element as ScrollViewer;
                if (viewer != null) return viewer;
            }

            return null;
        }

        // Lists show all their items (they're not virtualized, for smooth scrolling): images are only
        // loaded once they're within a screen of the visible part, top first
        private void RequestIfVisible()
        {
            if (requested || !IsLoaded) return;

            if (scrollViewer != null && scrollViewer.ViewportHeight > 0)
            {
                Rect bounds;
                try
                {
                    var parent = VisualTreeHelper.GetParent(this) as UIElement ?? this;
                    bounds = parent.TransformToAncestor(scrollViewer)
                        .TransformBounds(new Rect(parent.RenderSize));
                }
                catch (InvalidOperationException)
                {
                    return; // not in the viewer's tree anymore
                }

                var height = scrollViewer.ViewportHeight;
                if (bounds.Bottom < -height || bounds.Top > height * 2) return;
            }

            requested = true;
            Reload();
        }

        private void Reload()
        {
            var videoId = VideoId;
            var hq = HighQuality;
            var width = DecodeWidth;
            var url = Url;

            if (!string.IsNullOrEmpty(url))
            {
                // real pictures (square album art) are shown as they are: not enlarged like the video pictures
                RenderTransform = Transform.Identity;

                ThumbnailLoader.LoadUrl(url, width, delegate(ImageSource image)
                {
                    if (Url != url || DecodeWidth != width) return;

                    Source = image ?? Themes.Icons.Get("nothumb");
                });
                return;
            }

            ClearValue(RenderTransformProperty);

            if (string.IsNullOrEmpty(videoId)) return;

            ThumbnailLoader.Load(videoId, hq, width, delegate(ImageSource image)
            {
                // changed while loading
                if (VideoId != videoId || HighQuality != hq || DecodeWidth != width) return;

                Source = image ?? Themes.Icons.Get("nothumb");
            });
        }
    }

    /// <summary>
    /// Hover overlay of a thumbnail (play / queue / download buttons).
    /// Clicks right after it appeared are ignored: a touch or pen tap (emulated as a mouse) delivers
    /// hover and click at once, so the first tap only reveals the buttons.
    /// </summary>
    public class ThumbnailOverlay : Grid
    {
        private const int ClickDelay = 200; // ms

        private DateTime shownAt;

        public ThumbnailOverlay()
        {
            IsVisibleChanged += delegate
            {
                if (IsVisible) shownAt = DateTime.UtcNow;
            };
        }

        protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if ((DateTime.UtcNow - shownAt).TotalMilliseconds < ClickDelay)
                e.Handled = true;

            base.OnPreviewMouseLeftButtonDown(e);
        }
    }
}
