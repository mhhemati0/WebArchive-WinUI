using System.Collections.ObjectModel;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using WebArchive.Interop;
using WebArchive.Services;
using WebArchive.ViewModels;

namespace WebArchive.Views;

/// <summary>Full-text search inside one archive (libzim/Xapian). Sets <see cref="SelectedUri"/>.</summary>
public sealed partial class SearchDialog : ContentDialog
{
    private const int MaxResults = 30;

    private readonly string _zimPath;
    private readonly string _archiveId;
    private readonly ZimArchive? _archive;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _debounce;
    private int _searchVersion;

    public ObservableCollection<PageRow> Results { get; } = new();
    public string? SelectedUri { get; private set; }

    public SearchDialog(string zimPath, string archiveTitle, string initialQuery = "")
    {
        InitializeComponent();
        _zimPath = zimPath;
        _archiveId = ZimService.ArchiveIdFor(zimPath);
        SubtitleText.Text = archiveTitle;

        _debounce = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(250);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => RunSearch();

        try
        {
            _archive = ZimService.Instance.Acquire(zimPath);
        }
        catch (Exception ex)
        {
            QueryBox.IsEnabled = false;
            ShowStatus("\uE783", "Couldn't Open Archive", ex.Message);
        }

        Closed += (_, _) =>
        {
            _debounce.Stop();
            if (_archive != null) ZimService.Instance.Release(_zimPath);
        };
        Opened += (_, _) => QueryBox.Focus(FocusState.Programmatic);

        if (initialQuery.Length > 0) QueryBox.Text = initialQuery;   // triggers the normal debounced search
    }

    private void ShowStatus(string glyph, string title, string text)
    {
        ResultsList.Visibility = Visibility.Collapsed;
        StatusPanel.Visibility = Visibility.Visible;
        StatusIcon.Glyph = glyph;
        StatusTitle.Text = title;
        StatusText.Text = text;
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        _debounce.Stop();
        _debounce.Start();
    }

    private void OnQueryKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            _debounce.Stop();
            RunSearch();
            e.Handled = true;
        }
    }

    private async void RunSearch()
    {
        if (_archive == null) return;
        var text = QueryBox.Text.Trim();
        int version = ++_searchVersion;
        Results.Clear();

        if (text.Length == 0)
        {
            ShowStatus("\uE721", "Search this Archive", "Type to search article titles and text.");
            return;
        }

        IReadOnlyList<ZimSearchHit> hits;
        try
        {
            hits = await Task.Run(() => _archive.Search(text, MaxResults));
        }
        catch (Exception)
        {
            hits = Array.Empty<ZimSearchHit>();
        }
        if (version != _searchVersion) return;   // a newer query is already running

        if (hits.Count == 0)
        {
            ShowStatus("\uE721", "No Results", $"No articles matched “{text}”.");
            return;
        }

        foreach (var hit in hits)
        {
            var title = string.IsNullOrEmpty(hit.Title) ? hit.Path : hit.Title;
            Results.Add(new PageRow(ZimUri.Build(_archiveId, hit.Path), title));
        }
        StatusPanel.Visibility = Visibility.Collapsed;
        ResultsList.Visibility = Visibility.Visible;
    }

    private void OnResultClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PageRow row)
        {
            SelectedUri = row.Uri;
            Hide();
        }
    }
}
