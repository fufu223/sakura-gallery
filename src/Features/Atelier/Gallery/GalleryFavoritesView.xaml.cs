using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace PrismShelf.Atelier.Gallery;

/// <summary>我的珍藏展架路由视图，展示展架筛选标签、自定义展架 CRUD、虚拟化收藏墙与空态引导。</summary>
public partial class GalleryFavoritesView : UserControl
{
    public GalleryFavoritesView()
    {
        InitializeComponent();
    }

    public event Action<string>? ShelfSelected;
    public event Action<string>? AddShelfRequested;
    public event Action<string>? DeleteShelfRequested;
    public event Action? GoExhibitionRequested;

    public ListBox List => FavoritesList;

    /// <summary>刷新顶部展架筛选按钮（自定义展架支持右键删除）。</summary>
    public void SetShelves(IEnumerable<(string Name, int Count, bool Active, bool CanDelete)> shelves, Style chipStyle)
    {
        ShelfTabsPanel.Children.Clear();
        foreach (var (name, count, active, canDelete) in shelves)
        {
            string captured = name;
            var btn = new Button
            {
                Content = $"{name}  {count}",
                Style = chipStyle,
                Tag = active ? "active" : null,
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = canDelete ? "右键可删除自定义展架" : null,
            };
            AutomationProperties.SetAutomationId(btn, $"ShelfFilter_{name}");
            btn.Click += (_, _) => ShelfSelected?.Invoke(captured);
            if (canDelete)
            {
                var menu = new ContextMenu();
                var deleteItem = new MenuItem { Header = $"删除展架「{captured}」" };
                deleteItem.Click += (_, _) => DeleteShelfRequested?.Invoke(captured);
                menu.Items.Add(deleteItem);
                btn.ContextMenu = menu;
            }
            ShelfTabsPanel.Children.Add(btn);
        }
    }

    public void SetItems(string summary, IEnumerable? items)
    {
        FavoritesSummaryText.Text = summary;
        FavoritesList.ItemsSource = items;
        FavoritesEmpty.Visibility = items is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddShelfClick(object sender, RoutedEventArgs e)
    {
        bool show = NewShelfBar.Visibility != Visibility.Visible;
        NewShelfBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            NewShelfInput.Clear();
            NewShelfInput.Focus();
        }
    }

    private void NewShelfSaveClick(object sender, RoutedEventArgs e) => SubmitNewShelf();

    private void NewShelfCancelClick(object sender, RoutedEventArgs e) => NewShelfBar.Visibility = Visibility.Collapsed;

    private void NewShelfInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { SubmitNewShelf(); e.Handled = true; }
        else if (e.Key == Key.Escape) { NewShelfBar.Visibility = Visibility.Collapsed; e.Handled = true; }
    }

    private void SubmitNewShelf()
    {
        string name = NewShelfInput.Text.Trim();
        if (name.Length == 0) return;
        NewShelfBar.Visibility = Visibility.Collapsed;
        NewShelfInput.Clear();
        AddShelfRequested?.Invoke(name);
    }

    private void GoExhibitionClick(object sender, RoutedEventArgs e) => GoExhibitionRequested?.Invoke();
}
