using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using WebArchive.Services;
using WebArchive.ViewModels;

namespace WebArchive.Views;

/// <summary>Browse the public Kiwix catalog and download ZIM files into the library folder.</summary>
public sealed partial class CatalogPage : UserControl
{
    private readonly DownloadManager _manager = DownloadManager.Instance;
    private int _searchVersion;

    public ObservableCollection<KiwixCardViewModel> Cards { get; } = new();

    public CatalogPage()
    {
        InitializeComponent();

        foreach (var (_, label) in KiwixClient.Languages) LanguageBox.Items.Add(label);
        foreach (var (_, label) in KiwixClient.Categories) CategoryBox.Items.Add(label);
        LanguageBox.SelectedIndex = 0;
        CategoryBox.SelectedIndex = 0;

        _manager.DownloadChanged += OnDownloadChanged;
        Unloaded += (_, _) => _manager.DownloadChanged -= OnDownloadChanged;
        Loaded += (_, _) => QueryBox.Focus(FocusState.Programmatic);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e) =>
        ContentGrid.Width = Math.Max(0, Math.Min(1280, e.NewSize.Width - 48));

    private void OnDownloadChanged(string id)
    {
        foreach (var card in Cards.Where(c => c.DownloadId == id)) card.Refresh();
    }

    private void OnQueryKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            _ = SearchAsync();
            e.Handled = true;
        }
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => _ = SearchAsync();

    private void ShowOnly(UIElement visible)
    {
        ResultsGrid.Visibility = visible == ResultsGrid ? Visibility.Visible : Visibility.Collapsed;
        LoadingPanel.Visibility = visible == LoadingPanel ? Visibility.Visible : Visibility.Collapsed;
        StatusPanel.Visibility = visible == StatusPanel ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowStatus(string glyph, string title, string text)
    {
        StatusIcon.Glyph = glyph;
        StatusTitle.Text = title;
        StatusText.Text = text;
        ShowOnly(StatusPanel);
    }

    private async Task SearchAsync()
    {
        var query = QueryBox.Text.Trim();
        var language = KiwixClient.Languages[Math.Max(0, LanguageBox.SelectedIndex)].Code;
        var category = KiwixClient.Categories[Math.Max(0, CategoryBox.SelectedIndex)].Code;
        int version = ++_searchVersion;

        ErrorBar.IsOpen = false;
        ShowOnly(LoadingPanel);

        List<KiwixEntry> entries;
        try
        {
            entries = await KiwixClient.FetchCatalogAsync(query, language, category);
        }
        catch (Exception ex)
        {
            if (version != _searchVersion) return;
            ShowStatus("\uEB5E", "Couldn't Reach the Library",
                string.IsNullOrEmpty(ex.Message) ? "Check your internet connection and try again." : ex.Message);
            return;
        }
        if (version != _searchVersion) return;

        Cards.Clear();
        if (entries.Count == 0)
        {
            ShowStatus("\uE721", "No Results", "Try a different search term or filter.");
            return;
        }

        foreach (var entry in entries)
        {
            var card = new KiwixCardViewModel(entry);
            if (card.DownloadUrl != null)
            {
                var existing = _manager.FindByZimId(card.ZimId);
                if (existing != null) card.DownloadId = existing.Id;
                card.Refresh();
            }
            Cards.Add(card);
            if (!string.IsNullOrEmpty(entry.IconUrl)) _ = LoadIconAsync(card, entry.IconUrl);
        }
        ShowOnly(ResultsGrid);
    }

    private static async Task LoadIconAsync(KiwixCardViewModel card, string url)
    {
        var data = await IconCache.GetAsync(url);
        // Back on the UI thread (the awaiting context), where BitmapImage must be created.
        var image = ImageHelper.FromBytes(data);
        if (image != null) card.Icon = image;
    }

    // ---------------------------------------------------------------- download

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        var source = (FrameworkElement)sender;
        if ((source.Tag ?? source.DataContext) is not KiwixCardViewModel card || card.DownloadUrl == null)
            return;

        var rec = _manager.GetDownload(card.DownloadId);
        if (rec == null)
        {
            if (_manager.CompletedPathFor(card.ZimId) != null) return;   // already in the library

            var filename = Path.GetFileName(new Uri(card.DownloadUrl).LocalPath);
            var folder = AppState.Instance.LibraryFolder;
            if (string.IsNullOrEmpty(folder))
            {
                folder = await Pickers.PickFolderAsync();
                if (string.IsNullOrEmpty(folder)) return;
                AppState.Instance.LibraryFolder = folder;
            }
            Begin(card, Path.Combine(folder, filename));
            return;
        }

        switch (rec.Status)
        {
            case DownloadStatus.Queued:
            case DownloadStatus.Downloading:
                _manager.PauseDownload(rec.Id);
                break;
            case DownloadStatus.Paused:
            case DownloadStatus.Failed:
                _manager.ResumeDownload(rec.Id);
                break;
        }
    }

    private void Begin(KiwixCardViewModel card, string targetPath)
    {
        try
        {
            var result = _manager.StartDownload(card.ZimId!, card.Title, card.DownloadUrl!, targetPath,
                card.Entry.SizeBytes);
            card.DownloadId = result.Kind == StartDownloadKind.AlreadyDownloaded ? null : result.Id;
            card.Refresh();
        }
        catch (Exception ex)
        {
            ErrorBar.Title = "Couldn't start the download";
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
    }
}
