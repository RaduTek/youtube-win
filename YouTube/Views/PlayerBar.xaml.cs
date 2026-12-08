using System;
using System.Windows.Controls;
using System.Windows.Input;
using YouTube.Controls;

namespace YouTube.Views
{
    /// <summary>
    /// Playback bar at the bottom of the Browse view, for a video that keeps playing there
    /// ("Keep playing when switching to Browse"). WatchView owns the player: it handles the buttons and
    /// keeps the bar up to date.
    /// </summary>
    public partial class PlayerBar : UserControl
    {
        public PlayerBar()
        {
            InitializeComponent();
        }

        /// <summary>
        /// The video (thumbnail, title, channel) was clicked
        /// </summary>
        public event EventHandler VideoClicked;

        public IconButton Prev { get { return PrevButton; } }
        public IconButton Play { get { return PlayButton; } }
        public IconButton Next { get { return NextButton; } }
        public IconButton Mute { get { return MuteButton; } }
        public SegmentToggleButton Repeat { get { return RepeatButton; } }
        public SegmentToggleButton Shuffle { get { return ShuffleButton; } }
        public SeekBar Seek { get { return SeekBar; } }
        public SegmentToggleButton VideoView { get { return VideoViewButton; } }

        /// <summary>
        /// Music mode: square art; the video / art switch is shown with Watch
        /// </summary>
        public void SetMusicMode(bool music, bool onWatch)
        {
            ThumbBox.Width = music ? 36 : 64;
            ThumbBox.Height = 36;

            // square: the picture is enlarged to fill it (see SquareVideoThumbnail)
            Thumb.Style = music ? (System.Windows.Style)FindResource("SquareVideoThumbnail") : null;
            VideoViewButton.Visibility = music && onWatch ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            VideoInfo.Cursor = onWatch ? Cursors.Arrow : Cursors.Hand;
            VideoInfo.ToolTip = onWatch ? null : "Switch to Watch";
        }

        public void SetTime(string text)
        {
            TimeText.Text = text;
        }

        public void SetVideo(string videoId, string thumbnailUrl, string title, string channel)
        {
            Thumb.Url = thumbnailUrl; // the album art of a song, else the video's picture
            Thumb.VideoId = videoId;
            TitleText.Text = title;
            TitleText.ToolTip = title;
            ChannelText.Text = channel;
        }

        private void VideoInfo_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (VideoClicked != null) VideoClicked(this, EventArgs.Empty);
        }
    }
}
