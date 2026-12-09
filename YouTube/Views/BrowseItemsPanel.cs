using System;
using System.Windows;
using System.Windows.Controls;

namespace YouTube.Views
{
    /// <summary>
    /// Layouts of the browse results
    /// </summary>
    public enum BrowseLayout
    {
        List, // a column of rows: thumbnail, title, description, info
        Tiles, // 2 - 3 columns of rows: thumbnail, title on two lines, info
        Grid, // 3 - 5 columns: large thumbnail, title and info below
        Playlist // the videos of a playlist: List, with the position before the thumbnail (not selectable)
    }

    /// <summary>
    /// Items panel of the browse results. In the List layout it stacks the items like a StackPanel; in the Tiles
    /// and Grid layouts videos are fixed size cells, as many to a row as fit whole (within the layout's limit),
    /// in rows centered in the panel; the other items (headers, sections, downloads, "load more") take a whole row.
    ///
    /// The layout is an inherited attached property, set on the list: the item templates use it too, to pick
    /// the video template of the layout.
    /// </summary>
    public class BrowseItemsPanel : Panel
    {
        public static readonly DependencyProperty LayoutProperty =
            DependencyProperty.RegisterAttached("Layout", typeof(BrowseLayout), typeof(BrowseItemsPanel),
                new FrameworkPropertyMetadata(BrowseLayout.List,
                    FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));

        /// <summary>
        /// Music mode: the thumbnails are square (and the artists' round). Inherited, set on the list, like the layout.
        /// </summary>
        public static readonly DependencyProperty MusicModeProperty =
            DependencyProperty.RegisterAttached("MusicMode", typeof(bool), typeof(BrowseItemsPanel),
                new FrameworkPropertyMetadata(false,
                    FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure));

        public static bool GetMusicMode(DependencyObject element)
        {
            return (bool)element.GetValue(MusicModeProperty);
        }

        public static void SetMusicMode(DependencyObject element, bool value)
        {
            element.SetValue(MusicModeProperty, value);
        }

        public static BrowseLayout GetLayout(DependencyObject element)
        {
            return (BrowseLayout)element.GetValue(LayoutProperty);
        }

        public static void SetLayout(DependencyObject element, BrowseLayout value)
        {
            element.SetValue(LayoutProperty, value);
        }

        private const double ColumnGap = 12;

        // Cells have a fixed width; a row has as many as fit whole (at least one), up to MaxColumns.
        // At the default window size the results are ~640 wide: 2 tiles or 3 grid cells.
        private const double TileWidth = 300;
        private const int TileMaxColumns = 3;
        private const double GridWidth = 190;
        private const int GridMaxColumns = 5;

        // Music: square thumbnails as wide as the cell; 5 to a row at a window width of 1024 (4 videos)
        private const double MusicGridWidth = 148;
        private const int MusicGridMaxColumns = 7;

        // List and Playlist: one item per row, as wide as the panel
        private bool IsStacked
        {
            get
            {
                var layout = GetLayout(this);
                return layout == BrowseLayout.List || layout == BrowseLayout.Playlist;
            }
        }

        private struct Columns
        {
            public int Count;
            public double Width; // of a cell
            public double RowWidth; // of the cells and gaps of a full row
        }

        private Columns GetColumns(double width)
        {
            var tiles = GetLayout(this) == BrowseLayout.Tiles;
            var music = GetMusicMode(this);
            var cellWidth = tiles ? TileWidth : (music ? MusicGridWidth : GridWidth);
            var maxColumns = tiles ? TileMaxColumns : (music ? MusicGridMaxColumns : GridMaxColumns);

            var count = (int)Math.Floor((width + ColumnGap) / (cellWidth + ColumnGap));
            count = Math.Max(1, Math.Min(maxColumns, count));

            return new Columns { Count = count, Width = cellWidth, RowWidth = cellWidth * count + ColumnGap * (count - 1) };
        }

        // videos are cells; the containers are ContentPresenters (ItemsControl) or ListBoxItems
        private static bool IsCell(UIElement child)
        {
            var presenter = child as ContentPresenter;
            if (presenter != null) return IsCellItem(presenter.Content);

            var element = child as FrameworkElement;
            return element != null && IsCellItem(element.DataContext);
        }

        private static bool IsCellItem(object item)
        {
            return item is VideoItem || item is PlaylistItem || item is ChannelItem;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsInfinity(availableSize.Width) ? 640 : availableSize.Width;

            if (IsStacked)
            {
                double height = 0, desiredWidth = 0;
                foreach (UIElement child in InternalChildren)
                {
                    child.Measure(new Size(width, double.PositiveInfinity));
                    height += child.DesiredSize.Height;
                    desiredWidth = Math.Max(desiredWidth, child.DesiredSize.Width);
                }

                return new Size(desiredWidth, height);
            }

            var columns = GetColumns(width);
            foreach (UIElement child in InternalChildren)
                child.Measure(new Size(IsCell(child) ? columns.Width : columns.RowWidth, double.PositiveInfinity));

            return new Size(columns.RowWidth, Arrange(columns, 0, false));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (IsStacked)
            {
                double y = 0;
                foreach (UIElement child in InternalChildren)
                {
                    var height = child.DesiredSize.Height;
                    child.Arrange(new Rect(0, y, finalSize.Width, height));
                    y += height;
                }

                return finalSize;
            }

            // rows centered, like the list items (which have a maximum width)
            var rows = GetColumns(finalSize.Width);
            Arrange(rows, Math.Max(0, Math.Floor((finalSize.Width - rows.RowWidth) / 2)), true);
            return finalSize;
        }

        /// <summary>
        /// Places the children in rows (when arrange is set) and returns the total height
        /// </summary>
        private double Arrange(Columns columns, double left, bool arrange)
        {
            var children = InternalChildren;
            double y = 0;
            var i = 0;

            while (i < children.Count)
            {
                var child = children[i];

                if (!IsCell(child))
                {
                    var height = child.DesiredSize.Height;
                    if (arrange) child.Arrange(new Rect(left, y, columns.RowWidth, height));
                    y += height;
                    i++;
                    continue;
                }

                // a row of cells: as high as its highest cell, the cells are top aligned
                var rowStart = i;
                double rowHeight = 0;
                while (i < children.Count && i - rowStart < columns.Count && IsCell(children[i]))
                {
                    rowHeight = Math.Max(rowHeight, children[i].DesiredSize.Height);
                    i++;
                }

                if (arrange)
                {
                    for (var j = rowStart; j < i; j++)
                    {
                        var x = left + (j - rowStart) * (columns.Width + ColumnGap);
                        children[j].Arrange(new Rect(x, y, columns.Width, rowHeight));
                    }
                }

                y += rowHeight;
            }

            return y;
        }
    }
}
