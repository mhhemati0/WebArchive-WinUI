using Microsoft.UI;
using Windows.ApplicationModel.DataTransfer;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using WinRT.Interop;
using WebArchive.Services;
using WebArchive.ViewModels;
using WebArchive.Views;

namespace WebArchive;

public sealed partial class MainWindow : Window, IZimPageHost
{
    private sealed class TabEntry
    {
        public required TabViewItem Item { get; init; }
        public required FrameworkElement Page { get; init; }
    }

    private readonly List<TabEntry> _tabs = new();
    private readonly WindowMinSize _minSize;
    private enum Section { Tabs, Downloads, Catalog, Settings }
    private Section _section = Section.Tabs;       // what the content area shows
    private TabEntry? _lastTab;                    // the tab to come back to from Downloads / Catalog
    private DownloadsPage? _downloadsPage;
    private CatalogPage? _catalogPage;
    private SettingsPage? _settingsPage;
    private bool _syncingChrome;                   // true while code (not the user) sets the toggles
    private readonly Dictionary<string, DownloadStatus> _downloadStatuses = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _toastTimer;
    private bool _libraryDirty;        // a download finished: home pages should rescan the folder

    public MainWindow()
    {
        InitializeComponent();
        Title = "Web Archives";
        SystemBackdrop = new MicaBackdrop();

        // Custom title bar: our own XAML row replaces the system one; caption buttons follow the theme.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarGrid);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        ApplyTheme();
        Root.ActualThemeChanged += (_, _) => ApplyCaptionTheme();
        Root.SizeChanged += (_, _) => { UpdateCaptionInset(); UpdateSearchBoxWidth(); };
        ApplyCaptionTheme();

        var hwnd = WindowNative.GetWindowHandle(this);
        _minSize = new WindowMinSize(hwnd, 360, 480);
        double scale = WindowMinSize.GetScale(hwnd);
        AppWindow.Resize(new SizeInt32((int)(1024 * scale), (int)(768 * scale)));
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico")); }
        catch (Exception) { }

        _toastTimer = DispatcherQueue.CreateTimer();
        _toastTimer.IsRepeating = false;
        _toastTimer.Tick += (_, _) => Toast.IsOpen = false;

        DownloadManager.Instance.DownloadChanged += OnDownloadChanged;
        DownloadManager.Instance.DownloadRemoved += _ => UpdateDownloadsIndicator();
        UpdateDownloadsIndicator();

        Closed += OnWindowClosed;
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnRootPointerPressed), true);
        Root.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnRootWheel), true);
        StartMiddleClickWatcher();

        RestoreSession();

        Root.Loaded += async (_, _) =>
        {
            if (AppState.Instance.ShowWelcome)
                await DialogService.ShowAsync(new WelcomeDialog());
        };
    }

    private void ApplyCaptionTheme()
    {
        var tb = AppWindow.TitleBar;
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        var fg = dark ? Colors.White : Colors.Black;
        var hover = dark ? Windows.UI.Color.FromArgb(40, 255, 255, 255) : Windows.UI.Color.FromArgb(30, 0, 0, 0);
        var pressed = dark ? Windows.UI.Color.FromArgb(70, 255, 255, 255) : Windows.UI.Color.FromArgb(60, 0, 0, 0);

        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        tb.ButtonForegroundColor = fg;
        tb.ButtonHoverForegroundColor = fg;
        tb.ButtonPressedForegroundColor = fg;
        tb.ButtonInactiveForegroundColor = dark ? Windows.UI.Color.FromArgb(255, 150, 150, 150)
                                                : Windows.UI.Color.FromArgb(255, 120, 120, 120);
        tb.ButtonHoverBackgroundColor = hover;
        tb.ButtonPressedBackgroundColor = pressed;
        UpdateCaptionInset();
    }

    /// <summary>Reserve room at the right edge so our buttons never sit under the caption buttons.</summary>
    private void UpdateCaptionInset()
    {
        double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        CaptionInsetColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / scale);
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _middleTimer?.Stop();
        PersistSession();
        Notifier.Shutdown();
        DownloadManager.Instance.Shutdown();
        AppState.Instance.Flush();
        foreach (var tab in _tabs.ToList()) (tab.Page as ZimPage)?.Dispose();
    }

    // ------------------------------------------------------------- theme & messages

    private void ApplyTheme()
    {
        if (Content is FrameworkElement root)
        {
            root.RequestedTheme = AppState.Instance.Theme switch
            {
                "light" => ElementTheme.Light,
                "dark" => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
        }
    }

    /// <summary>A short message at the bottom of the window, optionally with one action button (e.g. Undo).</summary>
    public void ShowMessage(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Informational,
        string? actionText = null, Action? action = null)
    {
        Toast.Title = title;
        Toast.Message = message;
        Toast.Severity = severity;
        if (actionText != null)
        {
            var button = new Button { Content = actionText };
            button.Click += (_, _) =>
            {
                Toast.IsOpen = false;
                action?.Invoke();
            };
            Toast.ActionButton = button;
        }
        else
        {
            Toast.ActionButton = null;
        }
        Toast.IsOpen = true;
        Toast.UpdateLayout();
        if (Motion.FindByName(Toast, "CloseButton") is Button toastClose)
            toastClose.CornerRadius = new CornerRadius(6);
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(actionText == null ? 5 : 9);
        _toastTimer.Start();
    }

    private void OnSettingChanged(string key)
    {
        switch (key)
        {
            case "theme":
                ApplyTheme();
                break;
            case "dark":
                foreach (var page in _tabs.Select(t => t.Page).OfType<ZimPage>())
                    page.SetDarkArticles(AppState.Instance.DarkArticles);
                break;
            case "folder":
                _libraryDirty = true;
                break;
            case "history":
                ShowMessage("History cleared", "The pages you visited are forgotten. Bookmarks are kept.",
                    InfoBarSeverity.Success);
                break;
        }
    }

    private void OnDownloadChanged(string id)
    {
        UpdateDownloadsIndicator();
        var rec = DownloadManager.Instance.GetDownload(id);
        if (rec == null) return;

        bool wasRunning = _downloadStatuses.TryGetValue(id, out var before) && before != DownloadStatus.Completed;
        _downloadStatuses[id] = rec.Status;
        if (rec.Status != DownloadStatus.Completed) return;

        _libraryDirty = true;
        if (!wasRunning) return;                     // already finished earlier: nothing new to report

        var title = string.IsNullOrEmpty(rec.Title) ? Path.GetFileName(rec.TargetPath) : rec.Title;
        var path = rec.TargetPath;
        ShowMessage("Download finished", title, InfoBarSeverity.Success, "Open", () => OpenZimFile(path, "", true));
        if (AppState.Instance.NotifyDownloads) Notifier.Show("Download finished", title);
    }

    // ------------------------------------------------------------ saved tabs

    private void PersistSession()
    {
        try
        {
            var list = new List<SessionTab>();
            int selected = 0;
            var current = CurrentTab ?? _lastTab;
            foreach (var item in Tabs.TabItems)
            {
                var entry = _tabs.FirstOrDefault(t => ReferenceEquals(t.Item, item));
                if (entry == null) continue;
                if (ReferenceEquals(entry, current)) selected = list.Count;
                list.Add(entry.Page is ZimPage zim
                    ? new SessionTab("zim", zim.ZimPath, zim.CurrentUri)
                    : new SessionTab("home", "", ""));
            }
            if (list.Count > 0) AppState.Instance.SaveSession(list, selected);
        }
        catch (Exception ex) { Log.Write($"Saving tabs failed: {ex.Message}"); }
    }

    private void RestoreSession()
    {
        var (saved, selected) = AppState.Instance.GetSession();
        if (AppState.Instance.RestoreTabs)
        {
            foreach (var tab in saved.Take(10))
            {
                if (tab.Kind == "zim" && File.Exists(tab.ZimPath))
                {
                    var page = new ZimPage(tab.ZimPath, tab.Uri, this);
                    AddTab(page, page.Title, ZimIcon(page));
                }
                else if (tab.Kind == "home")
                {
                    AddNewTab();
                }
            }
        }
        if (_tabs.Count == 0)
        {
            AddNewTab();
            return;
        }
        Tabs.SelectedItem = _tabs[Math.Clamp(selected, 0, _tabs.Count - 1)].Item;
        ApplyVisibility();                 // show the chosen page right away (do not wait for an event)
        UpdateChrome();
    }

    // ------------------------------------------------------- drag & drop (.zim)

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.DragUIOverride.Caption = "Open ZIM archive";
    }

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        List<string> zims;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            zims = items.OfType<Windows.Storage.StorageFile>()
                .Where(f => string.Equals(f.FileType, ".zim", StringComparison.OrdinalIgnoreCase))
                .Select(f => f.Path).ToList();
        }
        catch (Exception)
        {
            zims = new List<string>();
        }
        finally
        {
            deferral.Complete();
        }

        if (zims.Count == 0)
        {
            ShowMessage("That is not a ZIM file", "Drop one or more .zim files here to open them.", InfoBarSeverity.Warning);
            return;
        }
        foreach (var path in zims) await OpenDroppedZimAsync(path);
    }

    private async Task OpenDroppedZimAsync(string path)
    {
        var folder = AppState.Instance.LibraryFolder;
        bool inLibrary = !string.IsNullOrEmpty(folder) &&
            Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase);

        if (!string.IsNullOrEmpty(folder) && !inLibrary)
        {
            var dialog = new ContentDialog
            {
                Title = "Add to your library?",
                Content = $"Copy \"{Path.GetFileName(path)}\" into your library folder so it always shows up on the home page, or just open it from where it is.",
                PrimaryButtonText = "Copy to library",
                SecondaryButtonText = "Just open",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
            };
            var result = await DialogService.ShowAsync(dialog);
            if (result == ContentDialogResult.None) return;
            if (result == ContentDialogResult.Primary)
            {
                var target = Path.Combine(folder, Path.GetFileName(path));
                try
                {
                    ShowMessage("Copying…", Path.GetFileName(path));
                    if (!File.Exists(target)) await Task.Run(() => File.Copy(path, target));
                    path = target;
                    _libraryDirty = true;
                    ShowMessage("Added to your library", Path.GetFileName(target), InfoBarSeverity.Success);
                }
                catch (Exception ex)
                {
                    ShowMessage("Couldn't copy the file", ex.Message, InfoBarSeverity.Error);
                }
            }
        }
        OpenZimFile(path, "", true);
    }

    // ------------------------------------------------------------------- tabs

    private TabEntry? CurrentTab =>
        Tabs.SelectedItem is TabViewItem item ? _tabs.FirstOrDefault(t => t.Item == item) : null;

    private ZimPage? CurrentZimPage => CurrentTab?.Page as ZimPage;

    private TabEntry AddTab(FrameworkElement page, string title, IconSource icon, int index = -1)
    {
        var item = new TabViewItem { Height = 32, Header = title, IconSource = icon };
        var entry = new TabEntry { Item = item, Page = page };
        item.ContextFlyout = BuildTabMenu(entry);
        // The tab's close button gets the same corner radius as the tab itself.
        item.Loaded += (_, _) =>
        {
            if (Motion.FindByName(item, "CloseButton") is Button close)
                close.CornerRadius = new CornerRadius(Math.Max(item.CornerRadius.TopLeft, 6));
        };

        page.Visibility = Visibility.Collapsed;
        ContentHost.Children.Add(page);
        _tabs.Add(entry);

        if (index >= 0 && index <= Tabs.TabItems.Count) Tabs.TabItems.Insert(index, item);
        else Tabs.TabItems.Add(item);
        Tabs.SelectedItem = item;
        UpdateTabStrip();
        return entry;
    }

    /// <summary>Called whenever tabs are added or removed.</summary>
    private void UpdateTabStrip()
    {
        ApplyVisibility();
        UpdateChrome();
        PersistSession();
    }

    // ------------------------------------------------------------ tab menu

    private MenuFlyout BuildTabMenu(TabEntry entry)
    {
        var menu = new MenuFlyout();
        void Add(string text, string glyph, Action action)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("Duplicate tab", "\uE8C8", () => DuplicateTab(entry));
        menu.Items.Add(new MenuFlyoutSeparator());
        Add("Close tab", "\uE711", () => CloseTab(entry));
        Add("Close other tabs", "\uE8BB", () => CloseOtherTabs(entry));
        Add("Close tabs to the right", "\uE76C", () => CloseTabsToTheRight(entry));
        return menu;
    }

    private void DuplicateTab(TabEntry entry)
    {
        if (!_tabs.Contains(entry)) return;
        int index = Tabs.TabItems.IndexOf(entry.Item) + 1;
        if (entry.Page is ZimPage zim)
        {
            var copy = new ZimPage(zim.ZimPath, zim.CurrentUri, this);
            AddTab(copy, copy.Title, ZimIcon(copy), index);
        }
        else
        {
            AddTab(MakeHomePage(), "Home", HomeIcon(), index);
        }
    }

    private void CloseTab(TabEntry entry)
    {
        if (!_tabs.Contains(entry)) return;
        if (_tabs.Count <= 1)
        {
            Tabs.SelectedItem = entry.Item;
            GoHome();
            return;
        }
        RemoveTab(entry);
    }

    private void CloseOtherTabs(TabEntry keep)
    {
        if (!_tabs.Contains(keep)) return;
        Tabs.SelectedItem = keep.Item;
        foreach (var other in _tabs.Where(t => t != keep).ToList()) RemoveTab(other);
    }

    private void CloseTabsToTheRight(TabEntry from)
    {
        int index = Tabs.TabItems.IndexOf(from.Item);
        if (index < 0) return;
        var doomed = _tabs.Where(t => Tabs.TabItems.IndexOf(t.Item) > index).ToList();
        if (doomed.Count == 0) return;
        Tabs.SelectedItem = from.Item;
        foreach (var tab in doomed) RemoveTab(tab);
    }

    private readonly Stack<SessionTab> _closedTabs = new();

    private void RemoveTab(TabEntry entry, bool remember = true)
    {
        if (remember && entry.Page is ZimPage closing && closing.CurrentUri.Length > 0)
        {
            _closedTabs.Push(new SessionTab("zim", closing.ZimPath, closing.CurrentUri));
            if (_closedTabs.Count > 20) { var keep = _closedTabs.Take(20).Reverse().ToList(); _closedTabs.Clear(); foreach (var k in keep) _closedTabs.Push(k); }
        }
        Tabs.TabItems.Remove(entry.Item);
        ContentHost.Children.Remove(entry.Page);
        _tabs.Remove(entry);
        (entry.Page as IDisposable)?.Dispose();
        UpdateTabStrip();
    }

    private TabEntry ReplaceCurrentTab(FrameworkElement page, string title, IconSource icon)
    {
        var old = CurrentTab;
        int index = old != null ? Tabs.TabItems.IndexOf(old.Item) : -1;
        var entry = AddTab(page, title, icon, index);
        if (old != null) RemoveTab(old, false);
        return entry;
    }

    private static IconSource HomeIcon() => new SymbolIconSource { Symbol = Symbol.Home };

    private static IconSource ZimIcon(ZimPage page) => page.Icon != null
        ? new ImageIconSource { ImageSource = page.Icon }
        : new FontIconSource { Glyph = "\uE8F1" };

    private HomePage MakeHomePage()
    {
        var home = new HomePage();
        home.OpenZim += path => OpenZimFile(path);
        home.HistoryClicked += path => ShowPageList(path, PageListMode.History);
        home.BookmarksClicked += path => ShowPageList(path, PageListMode.Bookmarks);
        home.SearchClicked += ShowSearch;
        home.StateChanged += UpdateChrome;
        home.OpenZimNewTab += path => OpenZimFile(path, "", true);
        home.OpenArticle += (path, uri) => OpenZimFile(path, uri);
        return home;
    }

    public void AddNewTab() => AddTab(MakeHomePage(), "Home", HomeIcon());

    private void GoHome()
    {
        if (_section != Section.Tabs) LeaveSection();
        if (CurrentTab?.Page is HomePage) return;
        ReplaceCurrentTab(MakeHomePage(), "Home", HomeIcon());
        UpdateChrome();
    }

    private void CloseCurrentTab()
    {
        if (_section != Section.Tabs) { LeaveSection(); return; }
        var tab = CurrentTab;
        if (tab == null) return;
        if (_tabs.Count <= 1) { GoHome(); return; }
        RemoveTab(tab);
    }

    private void OnAddTabButtonClick(TabView sender, object args) => AddNewTab();

    private void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        var entry = _tabs.FirstOrDefault(t => t.Item == args.Tab);
        if (entry == null) return;
        if (_tabs.Count <= 1)
        {
            // Closing the only tab returns to the home page instead of leaving an empty window.
            Tabs.SelectedItem = entry.Item;
            GoHome();
            return;
        }
        RemoveTab(entry);
    }

    private void OnSelectedTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem != null)
        {
            _section = Section.Tabs;                 // picking a tab always leaves Downloads / Catalog
            _lastTab = CurrentTab;
        }
        else if (_section == Section.Tabs)
        {
            return;                                  // transient null while tabs are being replaced
        }
        ApplyVisibility();
        UpdateChrome();
    }

    // ---------------------------------------------------------- opening pages

    private void OpenZimFile(string zimPath, string targetUri = "", bool newTab = false)
    {
        LeaveSection();
        AppState.Instance.AddRecent(zimPath);
        if (targetUri.Length > 0)
        {
            var existing = FindTabShowingPage(zimPath, ZimUri.EntryPath(targetUri), null);
            if (existing != null)
            {
                Tabs.SelectedItem = existing.Item;
                return;
            }
        }

        if (targetUri.Length == 0 && !newTab)
        {
            // Library click on an archive that is already open: go to that tab instead of cloning it.
            var open = _tabs.FirstOrDefault(t => t.Page is ZimPage zp && PathEquals(zp.ZimPath, zimPath));
            if (open != null)
            {
                Tabs.SelectedItem = open.Item;
                return;
            }
        }

        var current = CurrentZimPage;
        if (!newTab && current != null && PathEquals(current.ZimPath, zimPath))
        {
            current.Navigate(targetUri.Length > 0 ? targetUri : current.RootUri);
            return;
        }

        var page = new ZimPage(zimPath, targetUri, this);
        if (newTab) AddTab(page, page.Title, ZimIcon(page));
        else ReplaceCurrentTab(page, page.Title, ZimIcon(page));
        UpdateChrome();
    }

    private TabEntry? FindTabShowingPage(string zimPath, string entryPath, ZimPage? exclude)
    {
        foreach (var tab in _tabs)
        {
            if (tab.Page is not ZimPage zp || zp == exclude || !PathEquals(zp.ZimPath, zimPath)) continue;
            var uri = zp.CurrentUri;
            if (uri.Length > 0 && ZimUri.EntryPath(uri) == entryPath) return tab;
        }
        return null;
    }

    private static bool PathEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // --------------------------------------------------------- IZimPageHost

    public void OpenLink(ZimPage from, string uri, bool newTab)
    {
        if (!ZimUri.IsZim(uri))
        {
            _ = DialogService.PromptExternalBrowserAsync(uri);
            return;
        }
        OpenZimFile(from.ZimPath, uri, newTab);
    }

    public bool TrySwitchToTabShowing(ZimPage from, string zimPath, string entryPath)
    {
        var match = FindTabShowingPage(zimPath, entryPath, from);
        if (match == null) return false;
        Tabs.SelectedItem = match.Item;
        return true;
    }

    /// <summary>Called by the article page for keys that WebView2 swallows. Combo format: "cs:t".</summary>
    public void OnShortcut(string combo) => HandleShortcut(combo);

    private bool IsFullScreen => AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen;

    private void SetFullScreen(bool on)
    {
        AppWindow.SetPresenter(on ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default);
    }

    private void SelectTabAt(int index)
    {
        var count = Tabs.TabItems.Count;
        if (count == 0) return;
        Tabs.SelectedIndex = ((index % count) + count) % count;
    }

    private void SelectTabOffset(int delta)
    {
        int cur = Tabs.SelectedItem != null ? Tabs.TabItems.IndexOf(Tabs.SelectedItem) : 0;
        SelectTabAt(cur + delta);
    }

    private void ReopenClosedTab()
    {
        if (_closedTabs.Count == 0)
        {
            ShowMessage("Nothing to reopen", "No tab has been closed yet.", InfoBarSeverity.Informational);
            return;
        }
        var t = _closedTabs.Pop();
        if (File.Exists(t.ZimPath)) OpenZimFile(t.ZimPath, t.Uri, true);
    }

    private async void PickAndOpenZim()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add(".zim");
            var file = await picker.PickSingleFileAsync();
            if (file != null) await OpenDroppedZimAsync(file.Path);
        }
        catch (Exception ex) { Log.Write($"Open file failed: {ex.Message}"); }
    }

    private void FocusSearch()
    {
        if (SearchBox.Visibility == Visibility.Visible) SearchBox.Focus(FocusState.Programmatic);
    }

    private void ZoomBy(int direction)
    {
        var zim = CurrentZimPage;
        if (zim == null) return;
        if (direction > 0) zim.ZoomIn(); else if (direction < 0) zim.ZoomOut(); else zim.ZoomReset();
        UpdateChrome();
    }

    /// <summary>
    /// Every keyboard shortcut ends up here. Modifiers: c = Ctrl, s = Shift, a = Alt.
    /// </summary>
    private void HandleShortcut(string combo)
    {
        var zim = CurrentZimPage;
        switch (combo)
        {
            // tabs
            case "c:t": AddNewTab(); break;
            case "c:w": case "c:f4": CloseCurrentTab(); break;
            case "cs:t": ReopenClosedTab(); break;
            case "c:tab": case "c:pagedown": SelectTabOffset(1); break;
            case "cs:tab": case "c:pageup": SelectTabOffset(-1); break;
            case "c:1": case "c:2": case "c:3": case "c:4": case "c:5": case "c:6": case "c:7": case "c:8":
                SelectTabAt(combo[2] - '1'); break;
            case "c:9": SelectTabAt(Tabs.TabItems.Count - 1); break;

            // navigation
            case "a:left": zim?.GoBack(); break;
            case "a:right": zim?.GoForward(); break;
            case "a:home": GoHome(); break;
            case "c:r": case ":f5":
                if (zim != null) zim.Reload();
                else if (CurrentTab?.Page is HomePage home) home.Reload();
                break;

            // page
            case "c:f": zim?.ShowFindBar(); break;
            case ":f3": zim?.FindNext(false); break;
            case "s:f3": zim?.FindNext(true); break;
            case "c:p": zim?.Print(); break;
            case "c:plus": ZoomBy(1); break;
            case "c:minus": ZoomBy(-1); break;
            case "c:0": ZoomBy(0); break;

            // app
            case "c:e": case "c:l": FocusSearch(); break;
            case "c:o": PickAndOpenZim(); break;
            case "c:j": ShowDownloads(); break;
            case "cs:s": ShowSection(Section.Settings); UpdateChrome(); break;
            case ":f11": SetFullScreen(!IsFullScreen); break;
            case ":escape": if (IsFullScreen) SetFullScreen(false); break;
            case "c:q": Application.Current.Exit(); break;
        }
    }

    private void OnAccel(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        var m = sender.Modifiers;
        var combo = ((m & Windows.System.VirtualKeyModifiers.Control) != 0 ? "c" : "") +
                    ((m & Windows.System.VirtualKeyModifiers.Shift) != 0 ? "s" : "") +
                    ((m & Windows.System.VirtualKeyModifiers.Menu) != 0 ? "a" : "") + ":";
        var key = sender.Key.ToString().ToLowerInvariant().Replace("number", "");
        key = key switch { "add" => "plus", "subtract" => "minus", _ => key };
        HandleShortcut(combo + key);
        args.Handled = true;
    }

    // ------------------------------------------------------------ mouse shortcuts

    // ---- middle-click on a tab. The tab strip lives in the title bar, where Windows may not deliver
    // middle-button events to XAML, so the button state is also watched directly and hit-tested here.

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out MousePoint p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref MousePoint p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MousePoint { public int X, Y; }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _middleTimer;
    private bool _middleWasDown;
    private long _lastMiddleClose;

    private bool MiddleCloseRecently() => Environment.TickCount64 - _lastMiddleClose < 400;

    private void StartMiddleClickWatcher()
    {
        _middleTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _middleTimer.Interval = TimeSpan.FromMilliseconds(30);
        _middleTimer.Tick += (_, _) => PollMiddleButton();
        _middleTimer.Start();
    }

    private void PollMiddleButton()
    {
        bool down = (GetAsyncKeyState(0x04) & 0x8000) != 0;      // VK_MBUTTON
        bool pressedNow = down && !_middleWasDown;
        _middleWasDown = down;
        if (!pressedNow || MiddleCloseRecently() || _section != Section.Tabs && _tabs.Count == 0) return;

        var hwnd = WindowNative.GetWindowHandle(this);
        if (GetForegroundWindow() != hwnd || Root.XamlRoot == null) return;
        if (!GetCursorPos(out var pt)) return;
        ScreenToClient(hwnd, ref pt);
        double scale = Root.XamlRoot.RasterizationScale;
        double x = pt.X / scale, y = pt.Y / scale;

        foreach (var entry in _tabs.ToList())
        {
            var item = entry.Item;
            if (item.ActualWidth <= 0) continue;
            var origin = item.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, 0));
            if (x >= origin.X && x <= origin.X + item.ActualWidth && y >= origin.Y && y <= origin.Y + item.ActualHeight)
            {
                _lastMiddleClose = Environment.TickCount64;
                CloseTab(entry);
                return;
            }
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(Root).Properties;
        if (props.IsMiddleButtonPressed)
        {
            DependencyObject? d = e.OriginalSource as DependencyObject;
            while (d != null && d is not TabViewItem) d = VisualTreeHelper.GetParent(d);
            var entry = d == null ? null : _tabs.FirstOrDefault(t => ReferenceEquals(t.Item, d));
            if (entry != null && !MiddleCloseRecently()) { _lastMiddleClose = Environment.TickCount64; CloseTab(entry); e.Handled = true; }
            return;
        }
        if (props.IsXButton1Pressed) { HandleShortcut("a:left"); e.Handled = true; }
        else if (props.IsXButton2Pressed) { HandleShortcut("a:right"); e.Handled = true; }
    }

    private void OnRootWheel(object sender, PointerRoutedEventArgs e)
    {
        var ctrl = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!ctrl || _section != Section.Tabs || CurrentZimPage == null) return;
        int delta = e.GetCurrentPoint(Root).Properties.MouseWheelDelta;
        ZoomBy(delta > 0 ? 1 : -1);
        e.Handled = true;
    }

    public void ShowNotice(string title, string message) =>
        ShowMessage(title, message, InfoBarSeverity.Warning);

    public void OnPageStateChanged(ZimPage page)
    {
        var entry = _tabs.FirstOrDefault(t => t.Page == page);
        if (entry == null) return;
        if (!string.IsNullOrEmpty(page.Title)) entry.Item.Header = page.Title;
        if (entry == CurrentTab) UpdateChrome();
    }

    // ----------------------------------------------------------------- dialogs

    private async void ShowPageList(string zimPath, PageListMode mode)
    {
        var meta = await Task.Run(() => ZimService.Instance.GetMetadata(zimPath));
        var dialog = new PageListDialog(zimPath, meta.Title, mode);
        await DialogService.ShowAsync(dialog);
        if (dialog.Changed) UpdateChrome();
        if (dialog.SelectedUri != null) OpenZimFile(zimPath, dialog.SelectedUri);
    }

    private void ShowSearch(string zimPath) => ShowSearchDialog(zimPath, "");

    private async void ShowSearchDialog(string zimPath, string query)
    {
        var meta = await Task.Run(() => ZimService.Instance.GetMetadata(zimPath));
        var dialog = new SearchDialog(zimPath, meta.Title, query);
        await DialogService.ShowAsync(dialog);
        if (dialog.SelectedUri != null) OpenZimFile(zimPath, dialog.SelectedUri);
    }

    // ------------------------------------------------- Downloads / Catalog sections

    private void ShowDownloads() => ShowSection(Section.Downloads);

    private void ShowCatalog() => ShowSection(Section.Catalog);

    /// <summary>
    /// Downloads and the catalog are pages of the window itself, not tabs: they replace the content area
    /// until a tab or Library is picked again.
    /// </summary>
    private void ShowSection(Section section)
    {
        if (section == Section.Tabs) { LeaveSection(); return; }

        if (section == Section.Downloads && _downloadsPage == null)
        {
            _downloadsPage = new DownloadsPage { Visibility = Visibility.Collapsed };
            _downloadsPage.OpenRequested += path => OpenZimFile(path, "", true);
            ContentHost.Children.Add(_downloadsPage);
        }
        if (section == Section.Catalog && _catalogPage == null)
        {
            _catalogPage = new CatalogPage { Visibility = Visibility.Collapsed };
            ContentHost.Children.Add(_catalogPage);
        }

        if (section == Section.Settings && _settingsPage == null)
        {
            _settingsPage = new SettingsPage { Visibility = Visibility.Collapsed };
            _settingsPage.SettingChanged += OnSettingChanged;
            ContentHost.Children.Add(_settingsPage);
        }

        _section = section;
        // No tab is "current" while a section is open, so clicking any tab (even the one we came from) returns to it.
        if (CurrentTab != null) _lastTab = CurrentTab;
        Tabs.SelectedItem = null;
        ApplyVisibility();
        UpdateChrome();
    }

    private void LeaveSection()
    {
        if (_section == Section.Tabs) return;
        _section = Section.Tabs;
        var target = _lastTab != null && _tabs.Contains(_lastTab) ? _lastTab : _tabs.FirstOrDefault();
        if (target != null) Tabs.SelectedItem = target.Item;      // fires SelectionChanged -> ApplyVisibility
        ApplyVisibility();
        UpdateChrome();
    }

    private void ApplyVisibility()
    {
        foreach (var tab in _tabs)
        {
            bool selected = _section == Section.Tabs && ReferenceEquals(tab.Item, Tabs.SelectedItem);
            bool wasHidden = tab.Page.Visibility == Visibility.Collapsed;
            tab.Page.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            if (selected && wasHidden && tab.Page is HomePage home)
            {
                if (_libraryDirty) { _libraryDirty = false; home.RefreshFolderState(); }
                Motion.FadeIn(tab.Page);
            }
        }
        if (_downloadsPage != null)
            _downloadsPage.Visibility = _section == Section.Downloads ? Visibility.Visible : Visibility.Collapsed;
        if (_catalogPage != null)
            _catalogPage.Visibility = _section == Section.Catalog ? Visibility.Visible : Visibility.Collapsed;
        if (_settingsPage != null)
            _settingsPage.Visibility = _section == Section.Settings ? Visibility.Visible : Visibility.Collapsed;
    }

    // ------------------------------------------------------------ toolbar state

    private void UpdateChrome()
    {
        var tab = CurrentTab;
        var zim = _section == Section.Tabs ? tab?.Page as ZimPage : null;

        HomeButton.IsEnabled = _section != Section.Tabs || tab?.Page is not HomePage;
        BackButton.IsEnabled = zim?.CanGoBack ?? false;
        ForwardButton.IsEnabled = zim?.CanGoForward ?? false;
        Nav.SelectedItem = _section switch
        {
            Section.Downloads => NavDownloads,
            Section.Catalog => NavCatalog,
            Section.Settings => Nav.SettingsItem,
            _ => tab?.Page is HomePage ? NavHome : null,
        };

        var home = tab?.Page as HomePage;
        bool libraryVisible = _section == Section.Tabs && home != null;
        ReloadButton.Visibility = libraryVisible ? Visibility.Visible : Visibility.Collapsed;
        if (home != null)
        {
            ReloadButton.IsEnabled = home.HasFolder && !home.IsScanning;
        }

        var zimVisible = zim != null ? Visibility.Visible : Visibility.Collapsed;
        BookmarkButton.Visibility = zimVisible;
        SavedButton.Visibility = zimVisible;
        PageOptionsButton.Visibility = zimVisible;
        SearchBox.Visibility = zimVisible;

        if (zim == null)
        {
            Crumbs.ItemsSource = _section switch
            {
                Section.Catalog => new List<string> { "Library", "Find archives" },
                Section.Downloads => new List<string> { "Library", "Downloads" },
                Section.Settings => new List<string> { "Library", "Settings" },
                _ => new List<string> { "Library" },
            };
            return;
        }

        var uri = zim.CurrentUri;
        bool bookmarked = uri.Length > 0 && AppState.Instance.IsBookmarked(zim.ZimPath, uri);
        BookmarkIcon.Glyph = bookmarked ? "\uE735" : "\uE734";
        ToolTipService.SetToolTip(BookmarkButton, bookmarked ? "Remove Bookmark" : "Bookmark Page");
        ZoomResetButton.Content = $"{(int)Math.Round(zim.Zoom * 100)}%";
        _syncingChrome = true;
        DarkArticleToggle.IsOn = AppState.Instance.DarkArticles;
        _syncingChrome = false;

        var crumbs = new List<string> { "Library", ZimService.DisplayName(zim.ZimPath) };
        var page = zim.CurrentTitle;
        if (!string.IsNullOrWhiteSpace(page)) crumbs.Add(page);
        Crumbs.ItemsSource = crumbs;
    }

    private void OnCrumbClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index == 0)
        {
            GoHome();
        }
        else if (args.Index == 1)
        {
            CurrentZimPage?.GoMainPage();      // archive segment = that archive's main page
        }
    }

    // ------------------------------------------------------------- side rail

    // ---------------------------------------------------------------- navigation

    private void OnNavItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.IsSettingsInvoked)
        {
            ShowSection(Section.Settings);
            return;
        }

        switch ((args.InvokedItemContainer as NavigationViewItem)?.Tag as string)
        {
            case "home":
                if (_section != Section.Tabs) LeaveSection();
                if (CurrentTab?.Page is not HomePage)
                {
                    // Already have a Library tab? Move to it instead of making a second one.
                    var existing = _tabs.FirstOrDefault(t => t.Page is HomePage);
                    if (existing != null) Tabs.SelectedItem = existing.Item;
                    else GoHome();
                }
                break;
            case "catalog":
                ShowSection(Section.Catalog);
                break;
            case "downloads":
                ShowSection(Section.Downloads);
                break;
        }
        UpdateChrome();     // keeps the highlighted item in step with the page actually shown
    }

    // ------------------------------------------------------- inline search

    private readonly Dictionary<string, string> _suggestions = new();
    private int _suggestVersion;

    private void UpdateSearchBoxWidth() =>
        SearchBox.Width = Math.Clamp(Root.ActualWidth * 0.24, 130, 280);

    private async void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;

        var zim = CurrentZimPage;
        var text = sender.Text.Trim();
        int version = ++_suggestVersion;
        if (zim == null || text.Length == 0)
        {
            sender.ItemsSource = null;
            return;
        }

        await Task.Delay(180);                       // debounce typing
        if (version != _suggestVersion) return;

        var path = zim.ZimPath;
        var id = ZimService.ArchiveIdFor(path);
        List<PageRow> rows;
        try
        {
            rows = await Task.Run(() =>
            {
                var archive = ZimService.Instance.Acquire(path);
                try
                {
                    return archive.Search(text, 8)
                        .Select(h => new PageRow(ZimUri.Build(id, h.Path), string.IsNullOrEmpty(h.Title) ? h.Path : h.Title))
                        .ToList();
                }
                finally { ZimService.Instance.Release(path); }
            });
        }
        catch (Exception)
        {
            rows = new List<PageRow>();
        }
        if (version != _suggestVersion) return;      // a newer keystroke is already running

        _suggestions.Clear();
        var titles = new List<string>();
        foreach (var row in rows)
            if (_suggestions.TryAdd(row.Title, row.Uri)) titles.Add(row.Title);
        sender.ItemsSource = titles;
    }

    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var zim = CurrentZimPage;
        if (zim == null) return;

        if (args.ChosenSuggestion is string title && _suggestions.TryGetValue(title, out var uri))
        {
            OpenZimFile(zim.ZimPath, uri);
        }
        else
        {
            var query = args.QueryText.Trim();
            if (query.Length > 0) ShowSearchDialog(zim.ZimPath, query);   // full results list
        }
        sender.Text = "";
        sender.ItemsSource = null;
    }

    private void UpdateDownloadsIndicator()
    {
        int active = DownloadManager.Instance.ListDownloads().Count(r =>
            r.Status is DownloadStatus.Queued or DownloadStatus.Downloading or DownloadStatus.Paused);

        DownloadsBadge.Value = active;
        DownloadsBadge.Visibility = active > 0 ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(NavDownloads, active > 0 ? $"Downloads ({active} active)" : "Downloads");
    }

    // ---------------------------------------------------------- toolbar events

    private void OnReloadLibraryClick(object sender, RoutedEventArgs e) => (CurrentTab?.Page as HomePage)?.Reload();

    private void OnHomeClick(object sender, RoutedEventArgs e) => GoHome();

    private void OnBackClick(object sender, RoutedEventArgs e) => CurrentZimPage?.GoBack();

    private void OnForwardClick(object sender, RoutedEventArgs e) => CurrentZimPage?.GoForward();

    private void OnSavedClick(object sender, RoutedEventArgs e) => CurrentZimPage?.ToggleSaved();

    private void OnBookmarkClick(object sender, RoutedEventArgs e)
    {
        var zim = CurrentZimPage;
        if (zim == null) return;
        var uri = zim.CurrentUri;
        if (uri.Length == 0) return;
        var title = string.IsNullOrEmpty(zim.CurrentTitle) ? uri : zim.CurrentTitle;
        var path = zim.ZimPath;

        bool added = AppState.Instance.ToggleBookmark(path, uri, title);
        if (added)
        {
            ShowMessage("Bookmark added", title, InfoBarSeverity.Success);
        }
        else
        {
            ShowMessage("Bookmark removed", title, InfoBarSeverity.Error, "Undo", () =>
            {
                AppState.Instance.ToggleBookmark(path, uri, title);
                zim.RefreshSaved();
                UpdateChrome();
            });
        }
        zim.RefreshSaved();
        UpdateChrome();
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) { CurrentZimPage?.ZoomIn(); UpdateChrome(); }

    private void OnZoomOutClick(object sender, RoutedEventArgs e) { CurrentZimPage?.ZoomOut(); UpdateChrome(); }

    private void OnZoomResetClick(object sender, RoutedEventArgs e) { CurrentZimPage?.ZoomReset(); UpdateChrome(); }

    private void OnFindClick(object sender, RoutedEventArgs e)
    {
        PageOptionsFlyout.Hide();
        CurrentZimPage?.ShowFindBar();
    }

    private void OnRandomClick(object sender, RoutedEventArgs e)
    {
        PageOptionsFlyout.Hide();
        CurrentZimPage?.OpenRandom();
    }

    private void OnDarkArticleToggled(object sender, RoutedEventArgs e)
    {
        if (_syncingChrome) return;
        AppState.Instance.DarkArticles = DarkArticleToggle.IsOn;
        OnSettingChanged("dark");
    }

    private void OnPrintClick(object sender, RoutedEventArgs e)
    {
        PageOptionsFlyout.Hide();
        CurrentZimPage?.Print();
    }

    private void OnMainPageClick(object sender, RoutedEventArgs e)
    {
        PageOptionsFlyout.Hide();
        CurrentZimPage?.GoMainPage();
    }
}
