using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace YouTube.Themes
{
    /// <summary>
    /// Icon images from Assets/Icons, in the set matching the system DPI: 120 for 120 DPI and up
    /// (when the icon has a 120 version), 96 otherwise.
    /// Every PNG carries the DPI of its set, so both sets have the same size in DIPs, and the 120 set is
    /// drawn 1:1 to device pixels at 120 DPI.
    /// </summary>
    public static class Icons
    {
        private static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>();
        private static int dpi;

        /// <summary>
        /// System DPI (the same for every monitor before Windows 8.1, and WPF 3.5 only uses this one)
        /// </summary>
        public static int SystemDpi
        {
            get
            {
                if (dpi == 0)
                {
                    try
                    {
                        using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero))
                            dpi = (int)Math.Round(g.DpiX);
                    }
                    catch (Exception)
                    {
                        dpi = 96;
                    }
                }

                return dpi;
            }
        }

        public static ImageSource Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;

            ImageSource image;
            if (cache.TryGetValue(key, out image)) return image;

            image = null;
            if (SystemDpi >= 120)
                image = Load("120", key);
            if (image == null)
                image = Load("96", key);

            cache[key] = image;
            return image;
        }

        private static ImageSource Load(string set, string key)
        {
            var uri = new Uri("pack://application:,,,/Assets/Icons/" + set + "/" + key + ".png");

            try
            {
                var info = Application.GetResourceStream(uri);
                if (info == null) return null;

                using (Stream stream = info.Stream)
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
            catch (IOException)
            {
                return null; // not in this set
            }
        }
    }

    /// <summary>
    /// XAML: Source="{theme:Icon PlayerPlay}"
    /// </summary>
    [MarkupExtensionReturnType(typeof(ImageSource))]
    public class IconExtension : MarkupExtension
    {
        public IconExtension()
        {
        }

        public IconExtension(string key)
        {
            Key = key;
        }

        [ConstructorArgument("key")]
        public string Key { get; set; }

        public override object ProvideValue(IServiceProvider serviceProvider)
        {
            return Icons.Get(Key);
        }
    }
}
