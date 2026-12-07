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

        public void SetTime(string text)
        {
            TimeText.Text = text;
        }

        public void SetVideo(string videoId, string title, string channel)
        {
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
