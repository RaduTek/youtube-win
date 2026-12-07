using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace YouTube.Themes
{
    /// <summary>
    /// true -> Visible, false -> Collapsed; with Invert the other way around
    /// </summary>
    public class BoolToVisibilityConverter : IValueConverter
    {
        public bool Invert { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var visible = value is bool && (bool)value;
            if (Invert) visible = !visible;

            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var visible = value is Visibility && (Visibility)value == Visibility.Visible;
            return Invert ? !visible : visible;
        }
    }

    /// <summary>
    /// Non-empty string -> Visible, null or empty -> Collapsed
    /// </summary>
    public class StringToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return string.IsNullOrEmpty(value as string) ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }

    /// <summary>
    /// Number -> star GridLength (proportional column widths, e.g. the rating bar)
    /// </summary>
    public class StarLengthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var number = System.Convert.ToDouble(value, CultureInfo.InvariantCulture);
            return new GridLength(Math.Max(0, number), GridUnitType.Star);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}

namespace YouTube.Themes
{
    /// <summary>
    /// A data template for items of a type
    /// </summary>
    public class TypeTemplate
    {
        public System.Type Type { get; set; }

        public DataTemplate Template { get; set; }
    }

    /// <summary>
    /// Picks the template of an item by its type, for lists with different kinds of items
    /// </summary>
    [System.Windows.Markup.ContentProperty("Templates")]
    public class TypeTemplateSelector : System.Windows.Controls.DataTemplateSelector
    {
        private readonly System.Collections.Generic.List<TypeTemplate> templates = new System.Collections.Generic.List<TypeTemplate>();

        public System.Collections.Generic.List<TypeTemplate> Templates
        {
            get { return templates; }
        }

        public override DataTemplate SelectTemplate(object item, DependencyObject container)
        {
            if (item != null)
            {
                foreach (var template in templates)
                {
                    if (template.Type.IsInstanceOfType(item))
                        return template.Template;
                }
            }

            return base.SelectTemplate(item, container);
        }
    }
}
