using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrismShelf.Atelier;

/// <summary>
/// 顶部搜索胶囊的实时下拉检索、快捷发现、键盘导航与画廊直达跳转。
/// </summary>
public partial class AtelierWindow
{
    private bool suppressSearchEvents;
    private CancellationTokenSource? searchThumbToken;

    private sealed class SearchDropdownItem : INotifyPropertyChanged
    {
        private ImageSource? thumbnail;

        public event PropertyChangedEventHandler? PropertyChanged;

        public required string KindBadge { get; init; }
        public required Brush KindBrush { get; init; }
        public required string Title { get; init; }
        public required string Subtitle { get; init; }
        public required string Initial { get; init; }
        public AtelierPiece? PreviewPiece { get; init; }
        public required Action Execute { get; init; }

        public ImageSource? Thumbnail
        {
            get => thumbnail;
            set
            {
                thumbnail = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
            }
        }
    }

    private void FocusSearchAndOpenDropdown()
    {
        SearchBox.Focus();
        OpenSearchDropdown();
    }

    private void SearchCapsuleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideButton(dep)) return;
        FocusSearchAndOpenDropdown();
        e.Handled = true;
    }

    private void SearchGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        UpdateSearchCapsuleAppearance(focused: true);
        OpenSearchDropdown();
    }

    private void SearchLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        UpdateSearchCapsuleAppearance(focused: false);
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        UpdateSearchInputChrome();
        if (suppressSearchEvents) return;

        string query = SearchBox.Text.Trim();
        if (query.Length > 0 || SearchBox.IsKeyboardFocused)
        {
            OpenSearchDropdown();
        }
        else
        {
            CloseSearchDropdown();
        }
    }

    private void SearchClearClick(object sender, RoutedEventArgs e)
    {
        if (activeSearchFilter.Length > 0)
        {
            activeSearchFilter = "";
            UpdateHeaderStatus();
            RebuildActiveRoute(preserveScroll: false);
        }

        SetSearchTextSilently("");
        SearchBox.Focus();
        OpenSearchDropdown();
    }

    private void SearchDropdownBackdropClick(object sender, MouseButtonEventArgs e)
    {
        CloseSearchDropdown();
        e.Handled = true;
    }

    private void SearchPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseSearchDropdown();
            RouteHost.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && SearchResultsList.Visibility == Visibility.Visible && SearchResultsList.Items.Count > 0)
        {
            SearchResultsList.SelectedIndex = Math.Min(SearchResultsList.Items.Count - 1, SearchResultsList.SelectedIndex + 1);
            SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && SearchResultsList.Visibility == Visibility.Visible && SearchResultsList.Items.Count > 0)
        {
            SearchResultsList.SelectedIndex = Math.Max(0, SearchResultsList.SelectedIndex - 1);
            SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (SearchResultsList.Visibility == Visibility.Visible && SearchResultsList.SelectedItem is SearchDropdownItem item)
            {
                ExecuteSearchItem(item);
            }
            else if (!string.IsNullOrWhiteSpace(SearchBox.Text))
            {
                ApplyCurrentGalleryFilter(SearchBox.Text.Trim());
            }

            e.Handled = true;
        }
    }

    private void SearchResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(SearchResultsList, source) is ListBoxItem { DataContext: SearchDropdownItem item })
        {
            ExecuteSearchItem(item);
        }
    }

    private void ExecuteSearchItem(SearchDropdownItem item)
    {
        CloseSearchDropdown();
        item.Execute();
    }

    private void OpenSearchDropdown()
    {
        if (fullCollection.Chapters.Count == 0) return;
        CloseDrawer();
        SearchDropdownOverlay.Visibility = Visibility.Visible;
        PopulateSearchDropdown();
    }

    private void CloseSearchDropdown()
    {
        CancelSearchThumbs();
        if (SearchDropdownOverlay.Visibility != Visibility.Visible) return;
        SearchDropdownOverlay.Visibility = Visibility.Collapsed;
    }

    private void SetSearchTextSilently(string value)
    {
        suppressSearchEvents = true;
        SearchBox.Text = value;
        suppressSearchEvents = false;
        UpdateSearchInputChrome();
    }

    private void UpdateSearchInputChrome()
    {
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchShortcutBadge.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchClearBtn.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateSearchCapsuleAppearance(bool focused)
    {
        if (SearchCapsule is null) return;
        SearchCapsule.SetResourceReference(Border.BackgroundProperty, focused ? "SearchFocusBg" : "SearchBg");
        SearchCapsule.SetResourceReference(Border.BorderBrushProperty, focused ? "BrandBlue" : "CardGlassBorder");
    }

    private void PopulateSearchDropdown()
    {
        string query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            CancelSearchThumbs();
            SearchResultsList.ItemsSource = null;
            SearchResultsList.Visibility = Visibility.Collapsed;
            SearchNoResultsText.Visibility = Visibility.Collapsed;
            SearchEmptyPanel.Visibility = Visibility.Visible;
            PopulateSearchQuickDiscover();
            SearchStatusText.Text = $"全馆 {fullCollection.PieceCount:N0} 幅作品";
            return;
        }

        SearchEmptyPanel.Visibility = Visibility.Collapsed;
        var items = BuildSearchResults(query);
        SearchResultsList.ItemsSource = items;
        if (items.Count > 0)
        {
            SearchResultsList.Visibility = Visibility.Visible;
            SearchNoResultsText.Visibility = Visibility.Collapsed;
            SearchResultsList.SelectedIndex = 0;
            SearchStatusText.Text = $"匹配 {items.Count} 项直达";
            AutomationProperties.SetHelpText(SearchBox, $"找到 {items.Count} 项搜索结果");
            LoadSearchThumbnailsAsync(items);
        }
        else
        {
            CancelSearchThumbs();
            SearchResultsList.Visibility = Visibility.Collapsed;
            SearchNoResultsText.Visibility = Visibility.Visible;
            SearchStatusText.Text = "无匹配项";
            AutomationProperties.SetHelpText(SearchBox, "没有匹配的画集、画师或作品");
        }
    }

    private void PopulateSearchQuickDiscover()
    {
        SearchQuickThemesPanel.Children.Clear();
        SearchQuickArtistsPanel.Children.Clear();
        SearchQuickTagsPanel.Children.Clear();

        var chipStyle = (Style)Resources["SegmentChipButton"];
        var ghostStyle = (Style)Resources["GhostTagChip"];

        foreach (var theme in fullCollection.Themes.Take(5))
        {
            var captured = theme;
            var btn = new Button
            {
                Content = $"{captured.Title}  {captured.Pieces.Count}",
                Style = chipStyle,
                Tag = currentRoute == GalleryRoute.Exhibition && activeThemeId == captured.Id ? "active" : null,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 6),
            };
            btn.Click += (_, _) =>
            {
                CloseSearchDropdown();
                activeThemeId = captured.Id;
                exhibitionLimit = PageStep;
                SwitchRoute(GalleryRoute.Exhibition);
            };
            SearchQuickThemesPanel.Children.Add(btn);
        }

        foreach (var artist in fullCollection.Artists.Take(6))
        {
            var captured = artist;
            var btn = new Button
            {
                Content = $"{captured.Name} ({captured.Pieces.Count})",
                Style = chipStyle,
                Tag = currentRoute == GalleryRoute.Explore && string.Equals(activeArtist, captured.Name, StringComparison.OrdinalIgnoreCase) ? "active" : null,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 6, 6),
            };
            btn.Click += (_, _) =>
            {
                CloseSearchDropdown();
                activeArtist = captured.Name;
                activeExploreTag = "";
                exploreLimit = PageStep;
                SwitchRoute(GalleryRoute.Explore);
            };
            SearchQuickArtistsPanel.Children.Add(btn);
        }

        foreach (var tag in fullCollection.TopTags.Take(8))
        {
            var captured = tag;
            var btn = new Button
            {
                Content = $"#{captured.Label}",
                Style = ghostStyle,
                Tag = currentRoute == GalleryRoute.Explore && string.Equals(activeExploreTag, captured.Tag, StringComparison.OrdinalIgnoreCase) ? "active" : null,
                Padding = new Thickness(9, 4, 9, 4),
                Margin = new Thickness(0, 0, 6, 6),
            };
            btn.Click += (_, _) =>
            {
                CloseSearchDropdown();
                JumpToExploreTag(captured.Tag);
            };
            SearchQuickTagsPanel.Children.Add(btn);
        }
    }

    private List<SearchDropdownItem> BuildSearchResults(string query)
    {
        var items = new List<SearchDropdownItem>();
        var brandBlue = (Brush)Resources["BrandBlue"];
        var brandSky = (Brush)Resources["BrandSky"];
        var sakuraPink = (Brush)Resources["SakuraPink"];
        var inkSecondary = (Brush)Resources["InkSecondary"];

        foreach (var chapter in fullCollection.Chapters
            .Where(c => c.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Kind.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        c.Byline.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(4))
        {
            var captured = chapter;
            items.Add(new SearchDropdownItem
            {
                KindBadge = "系列",
                KindBrush = brandBlue,
                Title = captured.Title,
                Subtitle = $"{captured.Numeral} · {captured.Kind} · {captured.Pieces.Count} 幅",
                Initial = string.IsNullOrEmpty(captured.Title) ? "集" : captured.Title[..1].ToUpperInvariant(),
                PreviewPiece = captured.Pieces.FirstOrDefault(),
                Execute = () =>
                {
                    openChapter = captured;
                    SwitchRoute(GalleryRoute.Collections);
                },
            });
        }

        foreach (var artist in fullCollection.Artists
            .Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(3))
        {
            var captured = artist;
            items.Add(new SearchDropdownItem
            {
                KindBadge = "画师",
                KindBrush = brandSky,
                Title = captured.Name,
                Subtitle = $"共收录 {captured.Pieces.Count} 幅作品 · 点击探索全部",
                Initial = string.IsNullOrEmpty(captured.Name) ? "画" : captured.Name[..1].ToUpperInvariant(),
                PreviewPiece = captured.Avatar,
                Execute = () =>
                {
                    activeArtist = captured.Name;
                    activeExploreTag = "";
                    exploreLimit = PageStep;
                    SwitchRoute(GalleryRoute.Explore);
                },
            });
        }

        foreach (var tag in fullCollection.TopTags
            .Where(t => t.Label.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                        t.Tag.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(3))
        {
            var captured = tag;
            items.Add(new SearchDropdownItem
            {
                KindBadge = "标签",
                KindBrush = sakuraPink,
                Title = $"#{captured.Label}",
                Subtitle = $"{captured.Count} 幅包含该视觉标签的作品",
                Initial = "#",
                Execute = () => JumpToExploreTag(captured.Tag),
            });
        }

        foreach (var piece in ApplySearch(fullCollection.AllPieces, query).Take(6))
        {
            var captured = piece;
            string author = captured.Author.Length > 0 ? captured.Author : "个人典藏";
            items.Add(new SearchDropdownItem
            {
                KindBadge = "作品",
                KindBrush = inkSecondary,
                Title = $"{captured.Group} · {author}",
                Subtitle = $"{captured.Width} × {captured.Height}" + (captured.Tags.Count > 0 ? $" · {string.Join(" / ", captured.Tags.Take(3))}" : ""),
                Initial = "画",
                PreviewPiece = captured,
                Execute = () => OpenSinglePieceLightbox(captured),
            });
        }

        if (items.Count > 0)
        {
            string capturedQuery = query;
            items.Add(new SearchDropdownItem
            {
                KindBadge = "筛选",
                KindBrush = brandBlue,
                Title = $"在当前画廊筛选“{capturedQuery}”全部结果",
                Subtitle = "收起弹窗并用此关键词过滤当前视图",
                Initial = "⌕",
                Execute = () => ApplyCurrentGalleryFilter(capturedQuery),
            });
        }

        return items;
    }

    private void ApplyCurrentGalleryFilter(string query)
    {
        activeSearchFilter = query;
        exhibitionLimit = PageStep;
        exploreLimit = PageStep;
        UpdateHeaderStatus();
        RebuildActiveRoute(preserveScroll: false);
    }

    private void OpenSinglePieceLightbox(AtelierPiece piece)
    {
        var owner = fullCollection.Chapters.FirstOrDefault(c =>
            c.Pieces.Any(p => string.Equals(p.FilePath, piece.FilePath, StringComparison.OrdinalIgnoreCase)))
            ?? fullCollection.Chapters.FirstOrDefault();
        if (owner is null) return;
        Lightbox.Open(piece, owner.Pieces, owner);
    }

    private async void LoadSearchThumbnailsAsync(IReadOnlyList<SearchDropdownItem> items)
    {
        CancelSearchThumbs();
        var token = (searchThumbToken = new CancellationTokenSource()).Token;
        foreach (var item in items)
        {
            if (token.IsCancellationRequested) return;
            if (item.PreviewPiece is not { } piece) continue;
            try
            {
                var bmp = await AtelierThumbs.GetAsync(piece, AtelierThumbs.Small, token);
                if (!token.IsCancellationRequested) item.Thumbnail = bmp;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
            {
            }
        }
    }

    private void CancelSearchThumbs()
    {
        searchThumbToken?.Cancel();
        searchThumbToken?.Dispose();
        searchThumbToken = null;
    }

    private static bool IsInsideButton(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current is not null)
        {
            if (current is Button) return true;
            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }
}
