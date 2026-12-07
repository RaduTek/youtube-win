using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace YouTube.Controls
{
    /// <summary>
    /// A button showing an icon image (header and player buttons). The look comes from the style.
    /// </summary>
    public class IconButton : Button
    {
        public static readonly DependencyProperty IconProperty =
            DependencyProperty.Register("Icon", typeof(ImageSource), typeof(IconButton));

        public ImageSource Icon
        {
            get { return (ImageSource)GetValue(IconProperty); }
            set { SetValue(IconProperty, value); }
        }
    }

    /// <summary>
    /// Light action button with an icon and a two-state text (Favorite / Favorited, Subscribe / Subscribed).
    /// IsChecked shows the state, it isn't changed by clicking: the owner updates it.
    /// </summary>
    public class ActionButton : ToggleButton
    {
        public static readonly DependencyProperty IconProperty =
            DependencyProperty.Register("Icon", typeof(ImageSource), typeof(ActionButton));

        public static readonly DependencyProperty HoverIconProperty =
            DependencyProperty.Register("HoverIcon", typeof(ImageSource), typeof(ActionButton));

        public static readonly DependencyProperty CheckedIconProperty =
            DependencyProperty.Register("CheckedIcon", typeof(ImageSource), typeof(ActionButton));

        public static readonly DependencyProperty TextProperty =
            DependencyProperty.Register("Text", typeof(string), typeof(ActionButton));

        public static readonly DependencyProperty CheckedTextProperty =
            DependencyProperty.Register("CheckedText", typeof(string), typeof(ActionButton));

        public ImageSource Icon
        {
            get { return (ImageSource)GetValue(IconProperty); }
            set { SetValue(IconProperty, value); }
        }

        public ImageSource HoverIcon
        {
            get { return (ImageSource)GetValue(HoverIconProperty); }
            set { SetValue(HoverIconProperty, value); }
        }

        public ImageSource CheckedIcon
        {
            get { return (ImageSource)GetValue(CheckedIconProperty); }
            set { SetValue(CheckedIconProperty, value); }
        }

        public string Text
        {
            get { return (string)GetValue(TextProperty); }
            set { SetValue(TextProperty, value); }
        }

        public string CheckedText
        {
            get { return (string)GetValue(CheckedTextProperty); }
            set { SetValue(CheckedTextProperty, value); }
        }

        protected override void OnToggle()
        {
            // state is set by the owner
        }
    }

    /// <summary>
    /// Guide sidebar item: icon and text, with a separate icon for the selected (checked) state
    /// </summary>
    public class GuideButton : RadioButton
    {
        public static readonly DependencyProperty IconProperty =
            DependencyProperty.Register("Icon", typeof(ImageSource), typeof(GuideButton));

        public static readonly DependencyProperty CheckedIconProperty =
            DependencyProperty.Register("CheckedIcon", typeof(ImageSource), typeof(GuideButton));

        public ImageSource Icon
        {
            get { return (ImageSource)GetValue(IconProperty); }
            set { SetValue(IconProperty, value); }
        }

        public ImageSource CheckedIcon
        {
            get { return (ImageSource)GetValue(CheckedIconProperty); }
            set { SetValue(CheckedIconProperty, value); }
        }

        /// <summary>
        /// Feed name or channel id this item selects
        /// </summary>
        public string FeedName { get; set; }

        protected override void OnToggle()
        {
            // selection is set by the owner, through the Click event
        }
    }

    /// <summary>
    /// One button of a group of joined buttons (browse layout selector). Content is the icon geometry;
    /// CornerRadius rounds the outer corners of the first and last buttons.
    /// </summary>
    public class SegmentButton : RadioButton
    {
        public static readonly DependencyProperty CornerRadiusProperty =
            DependencyProperty.Register("CornerRadius", typeof(CornerRadius), typeof(SegmentButton));

        public CornerRadius CornerRadius
        {
            get { return (CornerRadius)GetValue(CornerRadiusProperty); }
            set { SetValue(CornerRadiusProperty, value); }
        }
    }

    /// <summary>
    /// A joined button that switches on and off (queue auto play, repeat and shuffle). Content is the icon geometry.
    /// </summary>
    public class SegmentToggleButton : ToggleButton
    {
        public static readonly DependencyProperty CornerRadiusProperty =
            DependencyProperty.Register("CornerRadius", typeof(CornerRadius), typeof(SegmentToggleButton));

        public CornerRadius CornerRadius
        {
            get { return (CornerRadius)GetValue(CornerRadiusProperty); }
            set { SetValue(CornerRadiusProperty, value); }
        }
    }
}
