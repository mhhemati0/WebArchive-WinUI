using System.Text.Json;
using System.Text.Json.Serialization;

namespace WebArchive.Services;

public sealed record PageEntry(string Uri, string Title);

/// <summary>One open tab, remembered between runs. Kind is "home" or "zim".</summary>
public sealed record SessionTab(string Kind, string ZimPath, string Uri);

/// <summary>
/// Bookmarks, per-archive history, the library folder and the welcome flag.
/// Persisted as JSON in %LOCALAPPDATA%\WebArchive\library-state.json (debounced writes).
/// </summary>
public sealed class AppState
{
    public static AppState Instance { get; } = new();

    public const int HistoryMaxEntries = 100;
    public const int RecentMaxEntries = 8;

    private sealed class Persisted
    {
        public Dictionary<string, List<PageEntry>> Bookmarks { get; set; } = new();
        public Dictionary<string, List<PageEntry>> History { get; set; } = new();
        public string? LibraryFolder { get; set; }
        public bool ShowWelcome { get; set; } = true;
        public List<string> Recent { get; set; } = new();
        public List<SessionTab> Session { get; set; } = new();
        public int SessionSelected { get; set; }
        public double DefaultZoom { get; set; } = 1.0;
        public string Theme { get; set; } = "system";
        public bool DarkArticles { get; set; }
        public bool RestoreTabs { get; set; } = true;
        public bool NotifyDownloads { get; set; } = true;
        public Dictionary<string, int> Scroll { get; set; } = new();
    }

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, List<PageEntry>> _bookmarks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<PageEntry>> _history = new(StringComparer.OrdinalIgnoreCase);
    private string? _libraryFolder;
    private bool _showWelcome = true;
    private readonly List<string> _recent = new();
    private List<SessionTab> _session = new();
    private int _sessionSelected;
    private double _defaultZoom = 1.0;
    private string _theme = "system";
    private bool _darkArticles, _restoreTabs = true, _notifyDownloads = true;
    private readonly Dictionary<string, int> _scroll = new(StringComparer.OrdinalIgnoreCase);
    private Timer? _saveTimer;
    private bool _savePending;

    private AppState() { }

    // ------------------------------------------------------------ persistence

    public void Load()
    {
        var file = AppPaths.StateFile;
        if (!File.Exists(file)) return;
        try
        {
            var data = JsonSerializer.Deserialize<Persisted>(File.ReadAllText(file), Json);
            if (data == null) return;
            lock (_lock)
            {
                foreach (var (k, v) in data.Bookmarks) _bookmarks[k] = v ?? new();
                foreach (var (k, v) in data.History) _history[k] = v ?? new();
                if (!string.IsNullOrEmpty(data.LibraryFolder) && Directory.Exists(data.LibraryFolder))
                    _libraryFolder = data.LibraryFolder;
                _showWelcome = data.ShowWelcome;
                _recent.AddRange((data.Recent ?? new()).Take(RecentMaxEntries));
                _session = data.Session ?? new();
                _sessionSelected = data.SessionSelected;
                _defaultZoom = Math.Clamp(data.DefaultZoom <= 0 ? 1.0 : data.DefaultZoom, 0.5, 3.0);
                _theme = data.Theme is "light" or "dark" ? data.Theme : "system";
                _darkArticles = data.DarkArticles;
                _restoreTabs = data.RestoreTabs;
                _notifyDownloads = data.NotifyDownloads;
                foreach (var (k, v) in data.Scroll ?? new()) _scroll[k] = v;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not load saved library state: {ex.Message}");
        }
    }

    private void ScheduleSave()
    {
        lock (_lock)
        {
            _savePending = true;
            _saveTimer ??= new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
            _saveTimer.Change(500, Timeout.Infinite);
        }
    }

    /// <summary>Writes immediately if a save is pending (called on shutdown).</summary>
    public void Flush()
    {
        bool pending;
        lock (_lock) pending = _savePending;
        if (pending) SaveNow();
    }

    private void SaveNow()
    {
        try
        {
            string json;
            lock (_lock)
            {
                _savePending = false;
                json = JsonSerializer.Serialize(new Persisted
                {
                    Bookmarks = _bookmarks.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
                    History = _history.ToDictionary(kv => kv.Key, kv => kv.Value.ToList()),
                    LibraryFolder = _libraryFolder,
                    ShowWelcome = _showWelcome,
                    Recent = _recent.ToList(),
                    Session = _session.ToList(),
                    SessionSelected = _sessionSelected,
                    DefaultZoom = _defaultZoom,
                    Theme = _theme,
                    DarkArticles = _darkArticles,
                    RestoreTabs = _restoreTabs,
                    NotifyDownloads = _notifyDownloads,
                    Scroll = _scroll.ToDictionary(kv => kv.Key, kv => kv.Value),
                }, Json);
            }
            var tmp = AppPaths.StateFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, AppPaths.StateFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not save library state: {ex.Message}");
        }
    }

    // ------------------------------------------------------- reading position

    private const int ScrollMaxEntries = 400;

    private static string ScrollKey(string zimPath, string uri)
    {
        int hash = uri.IndexOf('#');
        return zimPath + "|" + (hash >= 0 ? uri[..hash] : uri);
    }

    public void SetScroll(string zimPath, string uri, int y)
    {
        if (string.IsNullOrEmpty(zimPath) || string.IsNullOrEmpty(uri)) return;
        var key = ScrollKey(zimPath, uri);
        lock (_lock)
        {
            if (y < 50) { if (!_scroll.Remove(key)) return; }
            else
            {
                _scroll[key] = y;
                if (_scroll.Count > ScrollMaxEntries)
                    foreach (var old in _scroll.Keys.Take(_scroll.Count - ScrollMaxEntries + 50).ToList()) _scroll.Remove(old);
            }
        }
        ScheduleSave();
    }

    public int GetScroll(string zimPath, string uri)
    {
        lock (_lock) return _scroll.TryGetValue(ScrollKey(zimPath, uri), out var y) ? y : 0;
    }

    // -------------------------------------------------------------- bookmarks

    public bool IsBookmarked(string zimPath, string uri)
    {
        lock (_lock)
            return _bookmarks.TryGetValue(zimPath, out var list) && list.Any(e => e.Uri == uri);
    }

    /// <summary>Adds the bookmark or removes it if present. Returns true if it is now bookmarked.</summary>
    public bool ToggleBookmark(string zimPath, string uri, string? title)
    {
        bool added;
        lock (_lock)
        {
            if (!_bookmarks.TryGetValue(zimPath, out var list))
                _bookmarks[zimPath] = list = new();

            int idx = list.FindIndex(e => e.Uri == uri);
            if (idx >= 0) { list.RemoveAt(idx); added = false; }
            else { list.Add(new PageEntry(uri, string.IsNullOrEmpty(title) ? uri : title)); added = true; }
        }
        ScheduleSave();
        return added;
    }

    public void RemoveBookmark(string zimPath, string uri)
    {
        lock (_lock)
        {
            if (_bookmarks.TryGetValue(zimPath, out var list)) list.RemoveAll(e => e.Uri == uri);
        }
        ScheduleSave();
    }

    public IReadOnlyList<PageEntry> GetBookmarks(string zimPath)
    {
        lock (_lock)
            return _bookmarks.TryGetValue(zimPath, out var list) ? list.ToList() : new List<PageEntry>();
    }

    // ---------------------------------------------------------------- history

    public void AddHistory(string zimPath, string uri, string? title)
    {
        if (string.IsNullOrEmpty(zimPath) || string.IsNullOrEmpty(uri)) return;
        lock (_lock)
        {
            if (!_history.TryGetValue(zimPath, out var list))
                _history[zimPath] = list = new();

            list.RemoveAll(e => e.Uri == uri);
            list.Insert(0, new PageEntry(uri, string.IsNullOrEmpty(title) ? uri : title));
            if (list.Count > HistoryMaxEntries)
                list.RemoveRange(HistoryMaxEntries, list.Count - HistoryMaxEntries);
        }
        ScheduleSave();
    }

    public void UpdateHistoryTitle(string zimPath, string uri, string? title)
    {
        if (string.IsNullOrEmpty(title)) return;
        bool changed = false;
        lock (_lock)
        {
            if (_history.TryGetValue(zimPath, out var list))
            {
                int idx = list.FindIndex(e => e.Uri == uri);
                if (idx >= 0) { list[idx] = new PageEntry(uri, title); changed = true; }
            }
        }
        if (changed) ScheduleSave();
    }

    public void RemoveHistory(string zimPath, string uri)
    {
        lock (_lock)
        {
            if (_history.TryGetValue(zimPath, out var list)) list.RemoveAll(e => e.Uri == uri);
        }
        ScheduleSave();
    }

    public IReadOnlyList<PageEntry> GetHistory(string zimPath)
    {
        lock (_lock)
            return _history.TryGetValue(zimPath, out var list) ? list.ToList() : new List<PageEntry>();
    }

    public void ClearHistory(string zimPath)
    {
        lock (_lock) _history[zimPath] = new();
        ScheduleSave();
    }

    // --------------------------------------------------------------- settings

    public string? LibraryFolder
    {
        get { lock (_lock) return _libraryFolder; }
        set { lock (_lock) _libraryFolder = value; ScheduleSave(); }
    }

    public bool ShowWelcome
    {
        get { lock (_lock) return _showWelcome; }
        set { lock (_lock) _showWelcome = value; ScheduleSave(); }
    }

    public double DefaultZoom
    {
        get { lock (_lock) return _defaultZoom; }
        set { lock (_lock) _defaultZoom = Math.Round(Math.Clamp(value, 0.5, 3.0), 2); ScheduleSave(); }
    }

    /// <summary>"system", "light" or "dark".</summary>
    public string Theme
    {
        get { lock (_lock) return _theme; }
        set { lock (_lock) _theme = value is "light" or "dark" ? value : "system"; ScheduleSave(); }
    }

    public bool DarkArticles
    {
        get { lock (_lock) return _darkArticles; }
        set { lock (_lock) _darkArticles = value; ScheduleSave(); }
    }

    public bool RestoreTabs
    {
        get { lock (_lock) return _restoreTabs; }
        set { lock (_lock) _restoreTabs = value; ScheduleSave(); }
    }

    public bool NotifyDownloads
    {
        get { lock (_lock) return _notifyDownloads; }
        set { lock (_lock) _notifyDownloads = value; ScheduleSave(); }
    }

    public void ClearAllHistory()
    {
        lock (_lock) _history.Clear();
        ScheduleSave();
    }

    // ----------------------------------------------------------------- recent

    /// <summary>Archives opened most recently, newest first.</summary>
    public IReadOnlyList<string> GetRecent()
    {
        lock (_lock) return _recent.ToList();
    }

    public void AddRecent(string zimPath)
    {
        if (string.IsNullOrEmpty(zimPath)) return;
        lock (_lock)
        {
            _recent.RemoveAll(p => string.Equals(p, zimPath, StringComparison.OrdinalIgnoreCase));
            _recent.Insert(0, zimPath);
            if (_recent.Count > RecentMaxEntries) _recent.RemoveRange(RecentMaxEntries, _recent.Count - RecentMaxEntries);
        }
        ScheduleSave();
    }

    // ---------------------------------------------------------------- session

    public void SaveSession(IEnumerable<SessionTab> tabs, int selectedIndex)
    {
        lock (_lock)
        {
            _session = tabs.ToList();
            _sessionSelected = selectedIndex;
        }
        ScheduleSave();
    }

    public (IReadOnlyList<SessionTab> Tabs, int Selected) GetSession()
    {
        lock (_lock) return (_session.ToList(), _sessionSelected);
    }
}
