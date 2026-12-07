using System;
using System.Windows;

namespace YouTube
{
    public partial class App : Application
    {
        /// <summary>
        /// Video to open at startup, from the command line: a video id or watch URL, optionally after "watch"
        /// </summary>
        public static string StartVideoId { get; private set; }

        [STAThread]
        public static void Main(string[] args)
        {
            if (Settings.Default.UpgradeRequired)
            {
                Settings.Default.Upgrade();
                Settings.Default.UpgradeRequired = false;
                Settings.Default.Save();
            }

            Utils.InitialSettings();

            if (args.Length == 1)
            {
                // try to parse arg as URL, if it fails assume it's a video ID
                StartVideoId = Utils.GetVideoUrlID(args[0], args[0]);
            }
            else if (args.Length >= 2 && args[0] == "watch")
            {
                StartVideoId = Utils.GetVideoUrlID(args[1], args[1]);
            }

            // smooth wheel scrolling and touch panning in all lists and pages
            Controls.ScrollHelper.Register();

            var app = new App();
            app.InitializeComponent();
            app.Run(new MainWindow());
        }
    }
}
