using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using System.Diagnostics;
using Microsoft.UI.Xaml.Controls;
using WebArchive.Services;
using WebArchive.ViewModels;

namespace WebArchive.Views;

public sealed partial class HomePage : UserControl
{
    private int _loadVersion;

    public event Action<string>? OpenZim;
    public event Action<string>? HistoryClicked;
    public event Action<string>? BookmarksClicked;
    public event Action<string>? SearchClicked;
    /// <summary>Raised when the folder or the scan state changes (the toolbar buttons follow it).</summary>
    public event Action? StateChanged;
    public event Action<string>? OpenZimNewTab;
    /// <summary>An article chosen from the "search all archives" box: (zim path, article uri).</summary>
    public event Action<string, string>? OpenArticle;

    public bool HasFolder => !string.IsNullOrEmpty(AppState.Instance.LibraryFolder);
    public bool IsScanning { get; private set; }

    public ObservableCollection<LibraryItem> Items { get; } = new();
    public ObservableCollection<LibraryItem> Recent { get; } = new();

    public HomePage()
    {
        InitializeComponent();
        Loaded += (_, _) => Motion.FadeIn(ContentPanel);
        RefreshFolderState();
    }

    private void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep the column centred, at most 900 wide, with 16 px of breathing room on narrow windows.
        ContentPanel.Width = Math.Max(0, Math.Min(900, e.NewSize.Width - 32));
    }

    // ------------------------------------------------------------ folder state

    public void RefreshFolderState()
    {
        var folder = AppState.Instance.LibraryFolder;
        if (!string.IsNullOrEmpty(folder))
        {
            _ = LoadLibraryAsync(folder);
        }
        else
        {
            Items.Clear();
            ShowStatus("\uE8B7", "No folder selected",
                "Choose/Create a folder to keep your ZIM files in", showButton: true);
            StateChanged?.Invoke();
        }
    }

    private void ShowStatus(string glyph, string title, string subtitle, bool showButton = false, bool busy = false)
    {
        StatusCard.Visibility = Visibility.Visible;
        LibraryGrid.Visibility = Visibility.Collapsed;
        GlobalSearch.Visibility = Visibility.Collapsed;
        RecentSection.Visibility = Visibility.Collapsed;
        StatusIcon.Glyph = glyph;
        StatusIcon.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        StatusRing.IsActive = busy;
        StatusRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StatusTitle.Text = title;
        StatusSubtitle.Text = subtitle;
        StatusSubtitle.Visibility = subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusButton.Visibility = showButton ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumn(StatusRing, 0);
    }

    private async Task LoadLibraryAsync(string folder)
    {
        int version = ++_loadVersion;
        Items.Clear();
        ShowStatus("", "Scanning folder…", "", busy: true);
        IsScanning = true;
        StateChanged?.Invoke();

        var files = await ZimService.Instance.ScanLibraryFolderAsync(folder);
        if (version != _loadVersion) return;   // a newer scan superseded this one

        IsScanning = false;
        StateChanged?.Invoke();

        if (files.Count == 0)
        {
            ShowStatus("\uE8B7", "No ZIM files found",
                $"Add .zim files to {folder}, then hit refresh.");
            return;
        }

        foreach (var zim in files)
        {
            DownloadManager.Instance.RegisterLocalZim(zim.Id, zim.Path);
            Items.Add(new LibraryItem
            {
                Path = zim.Path,
                DisplayName = zim.DisplayName,
                SizeText = zim.SizeText,
                Icon = ImageHelper.FromBytes(zim.Icon),
            });
        }
        StatusCard.Visibility = Visibility.Collapsed;
        LibraryGrid.Visibility = Visibility.Visible;
        GlobalSearch.Visibility = Visibility.Visible;
        RefreshRecent();
    }

    // ------------------------------------------------------------------ recent

    /// <summary>Rebuilds "Recently opened" from the saved list (only archives still in the library).</summary>
    public void RefreshRecent()
    {
        Recent.Clear();
        foreach (var path in AppState.Instance.GetRecent())
        {
            var item = Items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
            if (item != null) Recent.Add(item);
        }
        RecentSection.Visibility = Recent.Count > 0 && Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------- search all archives

    private readonly Dictionary<string, (string Path, string Uri)> _globalHits = new();
    private int _globalVersion;

    private async void OnGlobalSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;

        int version = ++_globalVersion;
        var text = sender.Text.Trim();
        if (text.Length < 2)
        {
            sender.ItemsSource = null;
            return;
        }

        await Task.Delay(250);                                   // debounce typing
        if (version != _globalVersion) return;

        var archives = Items.Take(20).Select(i => (i.Path, i.DisplayName)).ToList();
        var found = await Task.Run(() =>
        {
            var list = new List<(string Label, string Path, string Uri)>();
            foreach (var (path, name) in archives)
            {
                if (version != _globalVersion) break;            // a newer query replaced this one
                try
                {
                    var archive = ZimService.Instance.Acquire(path);
                    try
                    {
                        var id = ZimService.ArchiveIdFor(path);
                        foreach (var hit in archive.Search(text, 3))
                        {
                            var title = string.IsNullOrEmpty(hit.Title) ? hit.Path : hit.Title;
                            list.Add(($"{title}  \u2014  {name}", path, ZimUri.Build(id, hit.Path)));
                        }
                    }
                    finally { ZimService.Instance.Release(path); }
                }
                catch (Exception) { /* archive without an index, or unreadable: skip it */ }
            }
            return list;
        });
        if (version != _globalVersion) return;

        _globalHits.Clear();
        var labels = new List<string>();
        foreach (var hit in found)
            if (_globalHits.TryAdd(hit.Label, (hit.Path, hit.Uri))) labels.Add(hit.Label);
        sender.ItemsSource = labels;
    }

    private void OnGlobalSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is string label && _globalHits.TryGetValue(label, out var hit))
        {
            OpenArticle?.Invoke(hit.Path, hit.Uri);
            sender.Text = "";
            sender.ItemsSource = null;
        }
        else if (sender.ItemsSource is List<string> { Count: > 0 } labels && _globalHits.TryGetValue(labels[0], out var first))
        {
            OpenArticle?.Invoke(first.Path, first.Uri);      // Enter without picking: open the best hit
            sender.Text = "";
            sender.ItemsSource = null;
        }
    }

    // ----------------------------------------------------------------- handlers

    private void OnChooseFolderClick(object sender, RoutedEventArgs e) => _ = ChooseFolderAsync();

    public async Task ChooseFolderAsync()
    {
        var path = await Pickers.PickFolderAsync();
        if (string.IsNullOrEmpty(path)) return;
        AppState.Instance.LibraryFolder = path;
        RefreshFolderState();
    }

    public void Reload()
    {
        var folder = AppState.Instance.LibraryFolder;
        if (!string.IsNullOrEmpty(folder)) _ = LoadLibraryAsync(folder);
    }

    private void OnLibraryItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is LibraryItem item) OpenZim?.Invoke(item.Path);
    }

    private static string PathOf(object sender) => (string)((FrameworkElement)sender).Tag;

    private void OnOpenNewTabClick(object sender, RoutedEventArgs e) => OpenZimNewTab?.Invoke(PathOf(sender));

    private void OnShowInFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{PathOf(sender)}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write($"Show in folder failed: {ex.Message}"); }
    }

    private void OnHistoryClick(object sender, RoutedEventArgs e) => HistoryClicked?.Invoke(PathOf(sender));

    private void OnBookmarksClick(object sender, RoutedEventArgs e) => BookmarksClicked?.Invoke(PathOf(sender));

    private void OnSearchClick(object sender, RoutedEventArgs e) => SearchClicked?.Invoke(PathOf(sender));

    private async void OnDetailsClick(object sender, RoutedEventArgs e)
    {
        var path = PathOf(sender);
        var details = await Task.Run(() => ZimService.Instance.GetFullDetails(path));
        await DialogService.ShowAsync(ZimDetailsDialog.Create(details));
    }
}
