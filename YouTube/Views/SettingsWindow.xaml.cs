using System;
using System.Collections.Generic;
using System.Deployment.Application;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using YouTube.Api;

namespace YouTube.Views
{
    public partial class SettingsWindow : Window
    {
        private readonly List<CheckBox> formatChecks = new List<CheckBox>();

        public SettingsWindow()
        {
            InitializeComponent();

            foreach (var quality in StreamSelector.Qualities)
                QualityBox.Items.Add(quality);

            foreach (var format in StreamSelector.KnownFormats)
            {
                var check = new CheckBox
                {
                    Content = format.Quality,
                    ToolTip = format.Description,
                    Tag = format.Id,
                    Margin = new Thickness(0, 0, 12, 4)
                };
                formatChecks.Add(check);
                FormatsPanel.Children.Add(check);
            }

            LoadSettings();
            ShowVersion();
        }

        private void LoadSettings()
        {
            var url = Settings.Default.InstanceBaseUrl;
            InstanceUrlText.Text = string.IsNullOrEmpty(url) ? "http://" : url;

            QualityBox.SelectedItem = Settings.Default.VideoQuality;
            if (QualityBox.SelectedIndex < 0) QualityBox.SelectedItem = "360p";

            var supported = new List<StreamFormat>(StreamSelector.SupportedFormats);
            foreach (var check in formatChecks)
                check.IsChecked = supported.Exists(f => f.Id == (int)check.Tag);

            AutoPlayCheck.IsChecked = Settings.Default.AutoPlayVideo;
            PlayInBrowseCheck.IsChecked = Settings.Default.PlayInBrowse;
            LargeControlsCheck.IsChecked = Settings.Default.LargePlayerControls;
            ClickToPlayPauseCheck.IsChecked = Settings.Default.ClickToPlayPause;

            var mode = PlaybackQueue.ParseMode(Settings.Default.QueueMode).ToString();
            foreach (ComboBoxItem item in QueueModeBox.Items)
            {
                if ((string)item.Tag == mode) QueueModeBox.SelectedItem = item;
            }

            DownloadFolderText.Text = Settings.Default.DownloadFolder;
            SaveWhilePlayingCheck.IsChecked = Settings.Default.SaveWhilePlaying;
        }

        private string InstanceUrl
        {
            get { return InstanceUrlText.Text.Trim().TrimEnd('/'); }
        }

        // checked formats, in the order of the known formats
        private string FormatsValue
        {
            get
            {
                var ids = new List<string>();
                foreach (var check in formatChecks)
                {
                    if (check.IsChecked == true) ids.Add(check.Tag.ToString());
                }
                return string.Join(",", ids.ToArray());
            }
        }

        private void Validate()
        {
            if (InstanceUrl.Length == 0)
                throw new Exception("Instance Base URL cannot be empty.");

            if (!Uri.IsWellFormedUriString(InstanceUrl, UriKind.Absolute))
                throw new Exception("Instance Base URL is not a valid URL.");

            if (FormatsValue.Length == 0)
                throw new Exception("At least one video format has to be supported.");

            var folder = DownloadFolderText.Text.Trim();
            if (folder.Length == 0)
                throw new Exception("Download Folder cannot be empty.");

            try
            {
                if (!Directory.Exists(folder))
                    Directory.CreateDirectory(folder);
            }
            catch (Exception ex)
            {
                throw new Exception("Download Folder is not a valid path. " + ex.Message);
            }
        }

        private void Save()
        {
            Settings.Default.InstanceBaseUrl = InstanceUrl;
            Settings.Default.VideoQuality = (string)QualityBox.SelectedItem;
            Settings.Default.SupportedFormats = FormatsValue;
            Settings.Default.AutoPlayVideo = AutoPlayCheck.IsChecked == true;
            Settings.Default.PlayInBrowse = PlayInBrowseCheck.IsChecked == true;
            Settings.Default.LargePlayerControls = LargeControlsCheck.IsChecked == true;
            Settings.Default.ClickToPlayPause = ClickToPlayPauseCheck.IsChecked == true;
            Settings.Default.QueueMode = (string)((ComboBoxItem)QueueModeBox.SelectedItem).Tag;
            Settings.Default.DownloadFolder = DownloadFolderText.Text.Trim();
            Settings.Default.SaveWhilePlaying = SaveWhilePlayingCheck.IsChecked == true;

            Settings.Default.Save();
        }

        private void OkButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Validate();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Settings Error", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            Save();
            DialogResult = true;
        }

        private void TestButton_Click(object sender, RoutedEventArgs e)
        {
            var url = InstanceUrl;
            if (!Uri.IsWellFormedUriString(url, UriKind.Absolute))
            {
                ShowTestResult("Not a valid URL.", false);
                return;
            }

            TestButton.IsEnabled = false;
            ShowTestResult("Testing...", true);

            Async.Run(
                () => GDataClient.TestInstance(url),
                ok =>
                {
                    TestButton.IsEnabled = true;
                    if (ok)
                        ShowTestResult("BackTube instance found.", true);
                    else
                        ShowTestResult("This is not a BackTube instance, videos may not play.", false);
                },
                ex =>
                {
                    TestButton.IsEnabled = true;
                    ShowTestResult("Could not connect, check the URL and network connection.", false);
                });
        }

        private void ShowTestResult(string text, bool ok)
        {
            TestResultText.Text = text;
            TestResultText.Foreground = ok ? SystemColors.ControlTextBrush : System.Windows.Media.Brushes.DarkRed;
            TestResultText.Visibility = Visibility.Visible;
        }

        private void BrowseFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.SelectedPath = DownloadFolderText.Text;

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    DownloadFolderText.Text = dialog.SelectedPath;
            }
        }

        private void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            var result = MessageBox.Show(this, "Clear the list of watched videos?", "Clear History",
                MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
                LocalFeed.History.Clear();
        }

        private void ShowVersion()
        {
            if (ApplicationDeployment.IsNetworkDeployed)
            {
                var deployment = ApplicationDeployment.CurrentDeployment;
                VersionText.Text = "Version " + deployment.CurrentVersion + " (ClickOnce)";

                deployment.CheckForUpdateCompleted += (s, e) =>
                {
                    if (e.Error != null || e.Cancelled) return;

                    VersionText.Text += e.UpdateAvailable
                        ? "\nVersion " + e.AvailableVersion + " will be installed on next launch."
                        : "\nYou are running the latest version.";
                };

                try
                {
                    deployment.CheckForUpdateAsync();
                }
                catch (Exception)
                {
                    // an update check is already running
                }
            }
            else
            {
                VersionText.Text = "Version " + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version + " (Standalone)";
            }
        }
    }
}
