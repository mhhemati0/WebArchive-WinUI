using System.Collections.ObjectModel;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using WebArchive.Services;
using WebArchive.ViewModels;

namespace WebArchive.Views;

/// <summary>What a reader page needs from the window that hosts it.</summary>
public interface IZimPageHost
{
    /// <summary>Open a link from this page (in this tab or a new one). Handles external URLs too.</summary>
    void OpenLink(ZimPage from, string uri, bool newTab);

    /// <summary>If another tab already shows this entry, switch to it and return true.</summary>
    bool TrySwitchToTabShowing(ZimPage from, string zimPath, string entryPath);

    /// <summary>Keyboard shortcut pressed while the web content had focus (t, w, f, j, q).</summary>
    void OnShortcut(string key);

    /// <summary>Shows a short message in the window.</summary>
    void ShowNotice(string title, string message);

    /// <summary>Title, URI, or navigation state changed.</summary>
    void OnPageStateChanged(ZimPage page);
}

/// <summary>A heading in the table of contents pane.</summary>
public sealed class TocEntry
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public int Level { get; set; } = 1;
    public Thickness Indent => new((Math.Clamp(Level, 1, 4) - 1) * 14, 0, 0, 0);
    public override string ToString() => Text;
}

/// <summary>An open archive rendered in a WebView2 through virtual https://&lt;id&gt;.zim.local/ addresses.</summary>
public sealed partial class ZimPage : UserControl, IDisposable
{
    private const double ZoomStep = 0.1, ZoomMin = 0.2, ZoomMax = 5.0;

    // Forwards shortcuts from inside the page, where XAML accelerators do not reach.
    // Combo format: modifiers (c = Ctrl, s = Shift, a = Alt) + ":" + key name.
    private const string ShortcutScript = @"
(function () {
  var names = { arrowleft: 'left', arrowright: 'right', '+': 'plus', '=': 'plus', '-': 'minus', '_': 'minus' };
  var allowed = ('c:t c:w cs:t c:f4 c:tab cs:tab c:pagedown c:pageup c:1 c:2 c:3 c:4 c:5 c:6 c:7 c:8 c:9 ' +
    'a:left a:right a:home c:r :f5 c:f :f3 s:f3  c:p c:plus c:minus c:0 c:e c:l c:o c:j cs:s :f11 :escape c:q').split(' ');
  function post(c) { window.chrome.webview.postMessage('key:' + c); }
  window.addEventListener('keydown', function (e) {
    if (e.metaKey) return;
    var k = (e.key || '').toLowerCase();
    var n = names[k] || k;
    var m = (e.ctrlKey ? 'c' : '') + (e.shiftKey && n !== 'plus' ? 's' : '') + (e.altKey ? 'a' : '');
    var combo = m + ':' + n;
    if (allowed.indexOf(combo) < 0) return;
    if (combo !== ':escape') e.preventDefault();
    post(combo);
  }, true);
  window.addEventListener('wheel', function (e) {
    if (!e.ctrlKey) return;
    e.preventDefault();
    post(e.deltaY < 0 ? 'c:plus' : 'c:minus');
  }, { passive: false, capture: true });
})();";

    // Reports the scroll position (debounced) so the app can resume where you stopped reading.
    private const string ScrollScript = @"
(function () {
  var t;
  window.addEventListener('scroll', function () {
    clearTimeout(t);
    t = setTimeout(function () {
      window.chrome.webview.postMessage('scroll:' + Math.round(window.scrollY || 0));
    }, 500);
  }, { passive: true });
})();";

    private readonly IZimPageHost _host;
    private string _filter = "";
    private bool _restoreNext;
    private readonly List<TocEntry> _tocAll = new();
    private readonly string? _initialUri;
    private bool _initStarted;
    private bool _initialLoadDone;
    private bool _disposed;
    private bool _acquired;
    private double _zoom = AppState.Instance.DefaultZoom;
    private string? _darkScriptId;

    // "Dark article": the page is inverted (and images/videos inverted back) by an injected stylesheet.
    private const string DarkCss =
        "html{background:#fff!important;filter:invert(1) hue-rotate(180deg)!important}" +
        "img,video,canvas,picture{filter:invert(1) hue-rotate(180deg)!important}";

    private static readonly string DarkAddScript = @"(function(){
  var add = function () {
    if (document.getElementById('wa-dark')) return true;
    var parent = document.head || document.documentElement;
    if (!parent) return false;
    var s = document.createElement('style'); s.id = 'wa-dark';
    s.textContent = " + JsonSerializer.Serialize(DarkCss) + @";
    parent.appendChild(s); return true;
  };
  if (!add()) new MutationObserver(function (m, o) { if (add()) o.disconnect(); }).observe(document, { childList: true, subtree: true });
})();";

    private const string DarkRemoveScript =
        "(function(){var s=document.getElementById('wa-dark'); if (s) s.remove();})();";

    private const string TocScript = @"(function(){
  var out = [], hs = document.querySelectorAll('h1,h2,h3,h4');
  for (var i = 0; i < hs.length && out.length < 300; i++) {
    var h = hs[i], t = (h.innerText || '').trim();
    if (!t) continue;
    if (!h.id) h.id = 'wa-h' + i;
    out.push({ id: h.id, text: t.substring(0, 120), level: parseInt(h.tagName.substring(1)) });
  }
  return out;
})()";

    public string ZimPath { get; }
    public string ArchiveId { get; }
    public string Title { get; private set; }
    public ImageSource? Icon { get; }
    public bool HasError { get; private set; }

    public string RootUri => ZimUri.Build(ArchiveId);
    public string CurrentUri => WebView.CoreWebView2?.Source ?? "";
    public string CurrentTitle => WebView.CoreWebView2?.DocumentTitle ?? "";
    public bool CanGoBack => WebView.CoreWebView2?.CanGoBack ?? false;
    public bool CanGoForward => WebView.CoreWebView2?.CanGoForward ?? false;
    public double Zoom => _zoom;
    public ObservableCollection<PageRow> BookmarkItems { get; } = new();
    public ObservableCollection<PageRow> HistoryItems { get; } = new();

    public bool IsPaneOpen => SidePane.Visibility == Visibility.Visible;
    public bool IsTocOpen => IsPaneOpen && TocExpander.IsExpanded;
    public bool IsSavedOpen => IsPaneOpen && (BookmarksExpander.IsExpanded || HistoryExpander.IsExpanded);

    public ZimPage(string zimPath, string? targetUri, IZimPageHost host)
    {
        InitializeComponent();
        ZimPath = zimPath;
        _host = host;
        _initialUri = string.IsNullOrEmpty(targetUri) ? null : targetUri;
        ArchiveId = ZimService.ArchiveIdFor(zimPath);

        try
        {
            ZimService.Instance.Acquire(zimPath);   // keeps the archive open for the request handler
            _acquired = true;
        }
        catch (Exception ex)
        {
            HasError = true;
            ShowError(ex.Message);
        }

        var meta = ZimService.Instance.GetMetadata(zimPath);
        Title = meta.Title;
        Icon = ImageHelper.FromBytes(meta.Icon);

        Loaded += async (_, _) => await InitializeAsync();
    }

    private void ShowError(string message)
    {
        WebView.Visibility = Visibility.Collapsed;
        ErrorPanel.Visibility = Visibility.Visible;
        ErrorText.Text = message;
    }

    // ----------------------------------------------------------- initialisation

    private async Task InitializeAsync()
    {
        if (_initStarted || HasError || _disposed) return;
        _initStarted = true;

        try
        {
            var env = await WebViewHost.GetEnvironmentAsync();
            await WebView.EnsureCoreWebView2Async(env);
            Log.Write($"WebView2 ready for {ZimPath}");
        }
        catch (Exception ex)
        {
            Log.Write($"WebView2 init failed: {ex}");
            HasError = true;
            ShowError("The WebView2 runtime could not be started: " + ex.Message);
            return;
        }
        if (_disposed) return;

        var core = WebView.CoreWebView2;
        core.Settings.AreDevToolsEnabled = true;      // F12 / right-click > Inspect while we debug
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;     // zoom comes from the page-options menu
        core.Settings.IsPinchZoomEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;

        core.AddWebResourceRequestedFilter(ZimUri.RequestFilter, CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += WebViewHost.HandleRequest;
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
        core.DocumentTitleChanged += (_, _) => OnTitleChanged();
        core.SourceChanged += (_, _) => _host.OnPageStateChanged(this);
        core.HistoryChanged += (_, _) => _host.OnPageStateChanged(this);
        core.DOMContentLoaded += (_, _) => ApplyZoom();
        core.ContextMenuRequested += OnContextMenuRequested;
        core.WebMessageReceived += OnWebMessageReceived;

        await core.AddScriptToExecuteOnDocumentCreatedAsync(ShortcutScript);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(ScrollScript);
        if (AppState.Instance.DarkArticles) await ApplyDarkAsync(true);

        var start = _initialUri ?? RootUri;
        Log.Write($"Navigate {start}");
        core.Navigate(start);
    }

    // --------------------------------------------------------------- navigation

    public void Navigate(string uri) => WebView.CoreWebView2?.Navigate(uri);

    public void GoBack() { if (CanGoBack) WebView.CoreWebView2.GoBack(); }

    public void GoForward() { if (CanGoForward) WebView.CoreWebView2.GoForward(); }

    public void GoMainPage() => Navigate(RootUri);

    public void Reload() => WebView.CoreWebView2?.Reload();

    /// <summary>F3 / Shift+F3: next or previous match, opening the find bar first if needed.</summary>
    public void FindNext(bool backwards)
    {
        if (FindBar.Visibility != Visibility.Visible) { ShowFindBar(); return; }
        Find(backwards, restart: false);
    }

    /// <summary>Opens a random article of this archive.</summary>
    public async void OpenRandom()
    {
        try
        {
            var path = await Task.Run(() =>
            {
                var archive = ZimService.Instance.Acquire(ZimPath);
                try { return archive.RandomEntryPath(); }
                finally { ZimService.Instance.Release(ZimPath); }
            });
            if (path != null) Navigate(ZimUri.Build(ArchiveId, path));
            else _host.ShowNotice("No articles found", "This archive has no pages to open at random.");
        }
        catch (EntryPointNotFoundException)
        {
            _host.ShowNotice("Native library is out of date",
                "Run setup-native.ps1 once more to rebuild ZimBridge.dll, then try again.");
        }
        catch (Exception ex)
        {
            Log.Write($"Random article failed: {ex.Message}");
            _host.ShowNotice("Could not open a random article", ex.Message);
        }
    }

    public void Print() => WebView.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.System);

    private void OnNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!_initialLoadDone) return;

        var uri = e.Uri;
        if (!ZimUri.IsZim(uri))
        {
            if (uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true;
            _host.OpenLink(this, uri, false);   // -> "Open in default browser?" prompt
            return;
        }

        // Entry already open in another tab? Switch to it instead of navigating.
        if (_host.TrySwitchToTabShowing(this, ZimPath, ZimUri.EntryPath(uri)))
            e.Cancel = true;
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        bool firstLoad = !_initialLoadDone;
        _initialLoadDone = true;
        Log.Write($"NavigationCompleted success={e.IsSuccess} status={e.HttpStatusCode} error={e.WebErrorStatus} uri={sender.Source}");

        if (firstLoad && (!e.IsSuccess || e.HttpStatusCode >= 400))
        {
            ShowError(e.IsSuccess
                ? $"The archive returned HTTP {e.HttpStatusCode} for its start page.\n\nDetails: {Log.FilePath}"
                : $"The page could not be loaded ({e.WebErrorStatus}).\n\nDetails: {Log.FilePath}");
        }
        _host.OnPageStateChanged(this);
        if (IsTocOpen) RefreshToc();

        bool restore = firstLoad || _restoreNext;
        _restoreNext = false;
        if (e.IsSuccess && e.HttpStatusCode < 400)
        {
            var uri = sender.Source;
            if (!string.IsNullOrEmpty(uri))
            {
                var title = sender.DocumentTitle;
                AppState.Instance.AddHistory(ZimPath, uri, string.IsNullOrEmpty(title) ? uri : title);

                // Resume reading where you stopped (not for #anchor links).
                if (restore && !uri.Contains('#'))
                {
                    int y = AppState.Instance.GetScroll(ZimPath, uri);
                    if (y > 0) RunScript($"window.scrollTo(0, {y});");
                }
            }
        }
        if (IsSavedOpen) RefreshSaved();
    }

    // Middle-click, Ctrl+click, target=_blank and window.open all arrive here.
    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        _host.OpenLink(this, e.Uri, true);
    }

    private void OnTitleChanged()
    {
        var title = WebView.CoreWebView2?.DocumentTitle;
        var uri = WebView.CoreWebView2?.Source;
        if (!string.IsNullOrEmpty(title))
        {
            Title = title;
            if (!string.IsNullOrEmpty(uri)) AppState.Instance.UpdateHistoryTitle(ZimPath, uri, title);
        }
        _host.OnPageStateChanged(this);
    }

    // -------------------------------------------------------------- context menu

    private void OnContextMenuRequested(CoreWebView2 sender, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        var target = e.ContextMenuTarget;
        if (!target.HasLinkUri) return;

        var uri = target.LinkUri;
        var items = e.MenuItems;
        items.Clear();

        CoreWebView2ContextMenuItem Make(string label, Action action)
        {
            var item = sender.Environment.CreateContextMenuItem(
                label, null, CoreWebView2ContextMenuItemKind.Command);
            item.CustomItemSelected += (_, _) => DispatcherQueue.TryEnqueue(() => action());
            return item;
        }

        items.Add(Make("Open Link", () => _host.OpenLink(this, uri, false)));
        items.Add(Make("Open Link in New Tab", () => _host.OpenLink(this, uri, true)));
        items.Add(Make("Copy Link Location", () =>
        {
            var data = new DataPackage();
            data.SetText(uri);
            Clipboard.SetContent(data);
        }));
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? message;
        try { message = e.TryGetWebMessageAsString(); } catch { return; }
        if (message == null) return;
        if (message.StartsWith("key:", StringComparison.Ordinal))
        {
            _host.OnShortcut(message.Substring(4));
        }
        else if (message.StartsWith("scroll:", StringComparison.Ordinal) &&
                 int.TryParse(message.AsSpan(7), out var y))
        {
            var src = WebView.CoreWebView2?.Source;
            if (!string.IsNullOrEmpty(src) && ZimUri.IsZim(src))
                AppState.Instance.SetScroll(ZimPath, src, y);
        }
    }

    // --------------------------------------------------------------------- zoom

    public void SetZoom(double zoom)
    {
        _zoom = Math.Round(Math.Clamp(zoom, ZoomMin, ZoomMax), 2);
        ApplyZoom();
    }

    public void ZoomIn() => SetZoom(_zoom + ZoomStep);

    public void ZoomOut() => SetZoom(_zoom - ZoomStep);

    public void ZoomReset() => SetZoom(1.0);

    // The WinUI WebView2 control does not expose the controller's ZoomFactor, so the zoom is
    // applied as CSS zoom on the document element (re-applied after every page load).
    private async void ApplyZoom()
    {
        var core = WebView.CoreWebView2;
        if (core == null) return;
        try
        {
            await core.ExecuteScriptAsync(
                $"document.documentElement.style.zoom = '{_zoom.ToString(System.Globalization.CultureInfo.InvariantCulture)}';");
        }
        catch (Exception) { }
    }

    // -------------------------------------------------------------- dark article

    /// <summary>Turns the inverted "dark article" rendering on or off for this page (and later pages).</summary>
    public async void SetDarkArticles(bool on) => await ApplyDarkAsync(on);

    private async Task ApplyDarkAsync(bool on)
    {
        var core = WebView.CoreWebView2;
        if (core == null || _disposed) return;
        try
        {
            if (_darkScriptId != null)
            {
                core.RemoveScriptToExecuteOnDocumentCreated(_darkScriptId);
                _darkScriptId = null;
            }
            if (on) _darkScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(DarkAddScript);
            await core.ExecuteScriptAsync(on ? DarkAddScript : DarkRemoveScript);
        }
        catch (Exception ex) { Log.Write($"Dark article failed: {ex.Message}"); }
    }

    // ------------------------------------------------- bookmarks and history panel

    // ------------------------------------------- right pane: contents, bookmarks, history

    // ---- slide in / out (plain XAML transform animation: hit-testing stays correct)
    private readonly TranslateTransform _paneShift = new();
    private Microsoft.UI.Xaml.Media.Animation.Storyboard? _paneStory;
    private bool _paneClosing;
    private const double PaneWidth = 320;

    private void AnimatePane(double from, double to, Action? done)
    {
        _paneStory?.Stop();
        SidePane.RenderTransform = _paneShift;
        var anim = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
        {
            From = from, To = to,
            Duration = new Duration(TimeSpan.FromMilliseconds(220)),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase
            {
                EasingMode = to == 0 ? Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut
                                     : Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseIn
            }
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, _paneShift);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "X");
        var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        story.Children.Add(anim);
        story.Completed += (_, _) => done?.Invoke();
        _paneStory = story;
        story.Begin();
    }

    private void ShowPane()
    {
        if (IsPaneOpen && !_paneClosing) return;
        _paneClosing = false;
        SidePane.Visibility = Visibility.Visible;
        AnimatePane(PaneWidth, 0, null);
    }

    private void HidePane()
    {
        if (!IsPaneOpen || _paneClosing) return;
        _paneClosing = true;
        AnimatePane(0, PaneWidth, () =>
        {
            if (!_paneClosing) return;
            SidePane.Visibility = Visibility.Collapsed;
            _paneClosing = false;
        });
    }

    private void OnPaneCloseClick(object sender, RoutedEventArgs e) => HidePane();

    public void ToggleSaved()
    {
        if (IsSavedOpen)
        {
            BookmarksExpander.IsExpanded = false;
            HistoryExpander.IsExpanded = false;
            if (!TocExpander.IsExpanded) HidePane();
            return;
        }
        ShowPane();
        BookmarksExpander.IsExpanded = true;
        RefreshSaved();
    }

    public void ToggleToc()
    {
        if (IsTocOpen)
        {
            TocExpander.IsExpanded = false;
            if (!BookmarksExpander.IsExpanded && !HistoryExpander.IsExpanded) HidePane();
            return;
        }
        ShowPane();
        TocExpander.IsExpanded = true;
        RefreshToc();
    }

    private void OnTocExpanding(Expander sender, ExpanderExpandingEventArgs args) => RefreshToc();

    private void OnSavedExpanding(Expander sender, ExpanderExpandingEventArgs args) => RefreshSaved();

    /// <summary>Reloads both lists; also called when a bookmark is added or removed.</summary>
    public void RefreshSaved()
    {
        if (!IsPaneOpen) return;
        bool Match(PageEntry e) => _filter.Length == 0 ||
            e.Title.Contains(_filter, StringComparison.CurrentCultureIgnoreCase);
        BookmarkItems.Clear();
        foreach (var e in AppState.Instance.GetBookmarks(ZimPath).Where(Match)) BookmarkItems.Add(new PageRow(e.Uri, e.Title));
        HistoryItems.Clear();
        foreach (var e in AppState.Instance.GetHistory(ZimPath).Where(Match)) HistoryItems.Add(new PageRow(e.Uri, e.Title));
        BookmarksEmpty.Text = _filter.Length > 0 ? "No matching bookmarks"
            : "Click the star in the top bar while reading to save pages here.";
        HistoryEmpty.Text = _filter.Length > 0 ? "No matching pages"
            : "Pages you visit in this archive will appear here.";

        BookmarksCount.Text = BookmarkItems.Count > 0 ? BookmarkItems.Count.ToString() : "";
        HistoryCount.Text = HistoryItems.Count > 0 ? HistoryItems.Count.ToString() : "";
        BookmarksList.Visibility = BookmarkItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BookmarksEmpty.Visibility = BookmarkItems.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        HistoryList.Visibility = HistoryItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HistoryEmpty.Visibility = HistoryItems.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        HistoryClearButton.Visibility = HistoryItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSavedItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PageRow row) { _restoreNext = true; Navigate(row.Uri); }
    }

    private void OnBookmarkRemoveClick(object sender, RoutedEventArgs e)
    {
        AppState.Instance.RemoveBookmark(ZimPath, (string)((FrameworkElement)sender).Tag);
        RefreshSaved();
        _host.OnPageStateChanged(this);     // refreshes the star in the toolbar
    }

    private void OnHistoryRemoveClick(object sender, RoutedEventArgs e)
    {
        AppState.Instance.RemoveHistory(ZimPath, (string)((FrameworkElement)sender).Tag);
        RefreshSaved();
    }

    private void OnHistoryClearClick(object sender, RoutedEventArgs e)
    {
        AppState.Instance.ClearHistory(ZimPath);
        RefreshSaved();
    }

    // ------------------------------------------------------- table of contents

    private sealed class TocJson
    {
        public string? Id { get; set; }
        public string? Text { get; set; }
        public int Level { get; set; }
    }

    private async void RefreshToc()
    {
        var core = WebView.CoreWebView2;
        if (core == null || _disposed) return;
        try
        {
            var raw = await core.ExecuteScriptAsync(TocScript);
            var items = JsonSerializer.Deserialize<List<TocJson>>(raw,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
            _tocAll.Clear();
            foreach (var item in items)
                if (!string.IsNullOrEmpty(item.Id) && !string.IsNullOrEmpty(item.Text))
                    _tocAll.Add(new TocEntry { Id = item.Id!, Text = item.Text!, Level = item.Level });
            BuildToc();
        }
        catch (Exception ex) { Log.Write($"TOC failed: {ex.Message}"); }
    }

    private void BuildToc()
    {
        TocTree.RootNodes.Clear();
        if (_filter.Length > 0)
        {
            foreach (var t in _tocAll.Where(t => t.Text.Contains(_filter, StringComparison.CurrentCultureIgnoreCase)))
                TocTree.RootNodes.Add(new TreeViewNode { Content = t });
        }
        else
        {
            var parents = new List<(int Level, TreeViewNode Node)>();
            foreach (var t in _tocAll)
            {
                var node = new TreeViewNode { Content = t, IsExpanded = true };
                while (parents.Count > 0 && parents[^1].Level >= t.Level) parents.RemoveAt(parents.Count - 1);
                if (parents.Count == 0) TocTree.RootNodes.Add(node); else parents[^1].Node.Children.Add(node);
                parents.Add((t.Level, node));
            }
        }
        TocEmpty.Text = _filter.Length > 0 ? "No matching headings" : "No headings in this page";
        TocEmpty.Visibility = TocTree.RootNodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPaneFilterChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        var text = sender.Text.Trim();
        if (text == _filter) return;
        bool starting = _filter.Length == 0 && text.Length > 0;
        _filter = text;
        if (starting)
        {
            TocExpander.IsExpanded = true;
            BookmarksExpander.IsExpanded = true;
            HistoryExpander.IsExpanded = true;
        }
        BuildToc();
        RefreshSaved();
    }

    private void OnTocInvoked(TreeView sender, TreeViewItemInvokedEventArgs e)
    {
        var content = (e.InvokedItem as TreeViewNode)?.Content ?? e.InvokedItem;
        if (content is not TocEntry entry) return;
        var id = JsonSerializer.Serialize(entry.Id);
        RunScript($"var el = document.getElementById({id}); if (el) el.scrollIntoView({{ behavior: 'smooth', block: 'start' }});");
    }

    // ------------------------------------------------------------------- find

    public void ShowFindBar()
    {
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus(FocusState.Programmatic);
        FindBox.SelectAll();
    }

    public void HideFindBar()
    {
        FindBar.Visibility = Visibility.Collapsed;
        RunScript("window.getSelection().removeAllRanges();");
        WebView.Focus(FocusState.Programmatic);
    }

    private void Find(bool backwards, bool restart)
    {
        var text = FindBox.Text;
        if (string.IsNullOrEmpty(text))
        {
            RunScript("window.getSelection().removeAllRanges();");
            return;
        }
        var quoted = JsonSerializer.Serialize(text);
        var collapse = restart
            ? "var s = window.getSelection(); if (s.rangeCount) s.collapseToStart();"
            : "";
        RunScript($"{collapse} window.find({quoted}, false, {(backwards ? "true" : "false")}, true, false, false, false);");
    }

    private async void RunScript(string script)
    {
        try { if (WebView.CoreWebView2 != null) await WebView.CoreWebView2.ExecuteScriptAsync(script); }
        catch (Exception) { }
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e) => Find(false, restart: true);

    private void OnFindNext(object sender, RoutedEventArgs e) => Find(false, restart: false);

    private void OnFindPrevious(object sender, RoutedEventArgs e) => Find(true, restart: false);

    private void OnFindClose(object sender, RoutedEventArgs e) => HideFindBar();

    private void OnFindKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            bool shift = Microsoft.UI.Input.InputKeyboardSource
                .GetKeyStateForCurrentThread(VirtualKey.Shift)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            Find(shift, restart: false);
            e.Handled = true;
        }
        else if (e.Key == VirtualKey.Escape)
        {
            HideFindBar();
            e.Handled = true;
        }
    }

    // ---------------------------------------------------------------- cleanup

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { WebView.Close(); } catch (Exception) { }
        if (_acquired)
        {
            _acquired = false;
            ZimService.Instance.Release(ZimPath);
        }
    }
}
