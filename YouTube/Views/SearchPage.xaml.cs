using System;
using System.Windows;
using System.Windows.Controls;
using YouTube.Api;

namespace YouTube.Views
{
    /// <summary>
    /// Search results: a list for each kind of result (videos, channels, playlists), loaded when first selected
    /// and kept, with their scroll positions. The filters apply to the videos.
    /// </summary>
    public partial class SearchPage : BrowsePage
    {
        // whether the filters are shown, kept while the program runs
        private static bool filtersShown;

        private readonly string query;
        private readonly SearchFilters filters = new SearchFilters(); // a new search starts with the defaults
        private SearchType type = SearchType.Videos;

        // the filter controls are being set, not by the user
        private bool updating = true;

        public SearchPage(string query)
        {
            this.query = query;

            InitializeComponent();

            VideosSearchButton.IsChecked = true;
            updating = false;

            UpdateFiltersToggle();
            SelectType(SearchType.Videos);
        }

        public string Query
        {
            get { return query; }
        }

        public override string LocationKey
        {
            get { return "search:" + query; }
        }

        #region Tabs

        private ResultsView ListOf(SearchType searchType)
        {
            return searchType == SearchType.Channels ? ChannelsList
                : searchType == SearchType.Playlists ? PlaylistsList
                : VideosList;
        }

        private void SelectType(SearchType searchType)
        {
            type = searchType;

            foreach (SearchType other in Enum.GetValues(typeof(SearchType)))
                ListOf(other).Visibility = other == searchType ? Visibility.Visible : Visibility.Collapsed;

            // the first time only: a list that was loaded stays as it is
            var list = ListOf(searchType);
            list.Start(() => LoadType(searchType, list));

            UpdateFiltersToggle();
        }

        private void LoadType(SearchType searchType, ResultsView list)
        {
            var typed = filters.Clone();
            typed.Type = searchType;

            var kind = searchType == SearchType.Channels ? ListKind.Channels
                : searchType == SearchType.Playlists ? ListKind.Playlists
                : ListKind.Videos;

            list.LoadFeed(GDataClient.SearchUrl(query, typed),
                new BrowseHeader { Text = "Search results for ", BoldText = query }, kind, null);
        }

        private void SearchType_Checked(object sender, RoutedEventArgs e)
        {
            if (updating) return;

            var selected = (SearchType)Enum.Parse(typeof(SearchType), (string)((FrameworkElement)sender).Tag);
            if (selected != type) SelectType(selected);
        }

        #endregion

        #region Filters

        // the filters link and panel; the server filters video searches only
        private void UpdateFiltersToggle()
        {
            var videos = type == SearchType.Videos;

            FiltersToggle.Visibility = videos ? Visibility.Visible : Visibility.Collapsed;
            FiltersPanel.Visibility = videos && filtersShown ? Visibility.Visible : Visibility.Collapsed;
            FiltersToggle.Content = filtersShown ? "Hide filters" : (filters.IsDefault ? "Show filters" : "Show filters (active)");
        }

        // sets the filter controls from the filters (after a reset)
        private void ShowFilters()
        {
            updating = true;
            try
            {
                SelectByTag(OrderByBox, filters.OrderBy);
                SelectByTag(TimeBox, filters.Time);
                SelectByTag(DurationBox, filters.Duration);
                SelectByTag(CategoryBox, filters.Category);
                HDBox.IsChecked = filters.HD;
                CaptionsBox.IsChecked = filters.Captions;
                CreativeCommonsBox.IsChecked = filters.CreativeCommons;
                ThreeDBox.IsChecked = filters.ThreeD;
                PaidBox.IsChecked = filters.PaidContent;
            }
            finally
            {
                updating = false;
            }
        }

        private static void SelectByTag(ComboBox box, string tag)
        {
            foreach (ComboBoxItem item in box.Items)
            {
                if ((string)item.Tag == (tag ?? ""))
                {
                    box.SelectedItem = item;
                    return;
                }
            }

            box.SelectedIndex = 0;
        }

        private static string TagOf(ComboBox box)
        {
            var item = box.SelectedItem as ComboBoxItem;
            return item != null ? (string)item.Tag : "";
        }

        private void FiltersToggle_Click(object sender, RoutedEventArgs e)
        {
            filtersShown = !filtersShown;
            UpdateFiltersToggle();
        }

        private void Filter_Changed(object sender, RoutedEventArgs e)
        {
            if (updating) return;

            filters.OrderBy = TagOf(OrderByBox);
            filters.Time = TagOf(TimeBox);
            filters.Duration = TagOf(DurationBox);
            filters.Category = TagOf(CategoryBox);
            filters.HD = HDBox.IsChecked == true;
            filters.Captions = CaptionsBox.IsChecked == true;
            filters.CreativeCommons = CreativeCommonsBox.IsChecked == true;
            filters.ThreeD = ThreeDBox.IsChecked == true;
            filters.PaidContent = PaidBox.IsChecked == true;

            ApplyFilters();
        }

        private void FiltersReset_Click(object sender, RoutedEventArgs e)
        {
            filters.OrderBy = filters.Time = filters.Duration = filters.Category = "";
            filters.HD = filters.Captions = filters.CreativeCommons = filters.ThreeD = filters.PaidContent = false;

            ShowFilters();
            ApplyFilters();
        }

        // only the videos are searched again; the other lists stay as they are
        private void ApplyFilters()
        {
            VideosList.Reload();
            UpdateFiltersToggle();
        }

        #endregion
    }
}
