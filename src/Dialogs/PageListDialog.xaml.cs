using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WebArchive.Services;
using WebArchive.ViewModels;

namespace WebArchive.Views;

public enum PageListMode { History, Bookmarks }

/// <summary>History / bookmarks of one archive. Sets <see cref="SelectedUri"/> when a page is chosen.</summary>
public sealed partial class PageListDialog : ContentDialog
{
    private readonly string _zimPath;
    private readonly PageListMode _mode;

    public ObservableCollection<PageRow> Items { get; } = new();
    public string? SelectedUri { get; private set; }

    /// <summary>True when bookmarks were removed (the window refreshes its star button).</summary>
    public bool Changed { get; private set; }

    public PageListDialog(string zimPath, string archiveTitle, PageListMode mode)
    {
        InitializeComponent();
        _zimPath = zimPath;
        _mode = mode;

        SubtitleText.Text = archiveTitle;
        if (mode == PageListMode.History)
        {
            Title = "History";
            EmptyIcon.Glyph = "\uE81C";
            EmptyTitle.Text = "No History";
            EmptyText.Text = "Pages you visit in this archive will appear here.";
            foreach (var e in AppState.Instance.GetHistory(zimPath)) Items.Add(new PageRow(e.Uri, e.Title));
        }
        else
        {
            Title = "Bookmarks";
            ClearAllButton.Visibility = Visibility.Collapsed;
            EmptyIcon.Glyph = "\uE734";
            EmptyTitle.Text = "No Bookmarks";
            EmptyText.Text = "Click the star in the top bar while reading to save pages here.";
            foreach (var e in AppState.Instance.GetBookmarks(zimPath)) Items.Add(new PageRow(e.Uri, e.Title));
        }
        Refresh();
    }

    private void Refresh()
    {
        bool has = Items.Count > 0;
        List.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        if (_mode == PageListMode.History)
            ClearAllButton.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PageRow row)
        {
            SelectedUri = row.Uri;
            Hide();
        }
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        var uri = (string)((FrameworkElement)sender).Tag;
        if (_mode == PageListMode.History) AppState.Instance.RemoveHistory(_zimPath, uri);
        else { AppState.Instance.RemoveBookmark(_zimPath, uri); Changed = true; }

        var row = Items.FirstOrDefault(r => r.Uri == uri);
        if (row != null) Items.Remove(row);
        Refresh();
    }

    private void OnClearAllClick(object sender, RoutedEventArgs e)
    {
        AppState.Instance.ClearHistory(_zimPath);
        Items.Clear();
        Refresh();
    }
}
