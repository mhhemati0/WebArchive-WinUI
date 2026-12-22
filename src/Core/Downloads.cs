// Kiwix catalog client and the resumable download manager.

namespace WebArchive.Services
{
    using System.Globalization;
    using System.Net.Http.Headers;
    using System.Security.Cryptography;
    using System.Text;
    using System.Xml.Linq;

    public sealed class KiwixEntry
    {
        public string Title { get; set; } = "Untitled";
        public string Summary { get; set; } = "";
        public string Language { get; set; } = "";
        public string Category { get; set; } = "";
        public long? SizeBytes { get; set; }
        public string? IconUrl { get; set; }
        public string? DownloadUrl { get; set; }
        public string? ZimId { get; set; }
    }

    /// <summary>Client for the public Kiwix OPDS catalog (library.kiwix.org).</summary>
    public static class KiwixClient
    {
        public const string LibraryBase = "https://library.kiwix.org";
        public const string EntriesEndpoint = LibraryBase + "/catalog/v2/entries";
        public const string UserAgent = "WebArchivesWinUI/1.0";

        public static readonly (string Code, string Label)[] Categories =
        {
            ("", "Any Category"), ("wikipedia", "Wikipedia"), ("wiktionary", "Wiktionary"),
            ("wikibooks", "Wikibooks"), ("wikinews", "Wikinews"), ("wikiquote", "Wikiquote"),
            ("wikisource", "Wikisource"), ("wikiversity", "Wikiversity"), ("wikivoyage", "Wikivoyage"),
            ("ted", "TED Talks"), ("gutenberg", "Project Gutenberg"), ("phet", "PhET Simulations"),
            ("vikidia", "Vikidia"), ("ifixit", "iFixit"), ("stack_exchange", "Stack Exchange"),
            ("other", "Other"),
        };

        public static readonly (string Code, string Label)[] Languages =
        {
            ("", "Any Language"), ("eng", "English"), ("fra", "French"), ("spa", "Spanish"),
            ("deu", "German"), ("ita", "Italian"), ("por", "Portuguese"), ("rus", "Russian"),
            ("ara", "Arabic"), ("zho", "Chinese"), ("jpn", "Japanese"), ("kor", "Korean"),
            ("hin", "Hindi"), ("ben", "Bengali"), ("urd", "Urdu"), ("fas", "Persian"),
            ("tur", "Turkish"), ("vie", "Vietnamese"), ("ind", "Indonesian"), ("pol", "Polish"),
            ("nld", "Dutch"), ("ukr", "Ukrainian"), ("ron", "Romanian"), ("ell", "Greek"),
            ("heb", "Hebrew"), ("tha", "Thai"), ("swa", "Swahili"), ("amh", "Amharic"),
            ("hau", "Hausa"),
        };

        /// <summary>Short-timeout client for the catalog and icons.</summary>
        public static HttpClient Http { get; } = CreateClient(TimeSpan.FromSeconds(15));

        internal static HttpClient CreateClient(TimeSpan timeout)
        {
            var handler = new SocketsHttpHandler
            {
                ConnectTimeout = TimeSpan.FromSeconds(30),
                AllowAutoRedirect = true,
            };
            var client = new HttpClient(handler) { Timeout = timeout };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("WebArchivesWinUI", "1.0"));
            return client;
        }

        public static async Task<List<KiwixEntry>> FetchCatalogAsync(
            string queryText, string language, string category, int count = 40,
            CancellationToken ct = default)
        {
            var parts = new List<string> { "count=" + count.ToString(CultureInfo.InvariantCulture) };
            if (!string.IsNullOrEmpty(queryText)) parts.Add("q=" + Uri.EscapeDataString(queryText));
            if (!string.IsNullOrEmpty(language)) parts.Add("lang=" + Uri.EscapeDataString(language));
            if (!string.IsNullOrEmpty(category)) parts.Add("category=" + Uri.EscapeDataString(category));

            var url = EntriesEndpoint + "?" + string.Join("&", parts);
            var xml = await Http.GetStringAsync(url, ct);
            return ParseCatalog(xml);
        }

        private static List<KiwixEntry> ParseCatalog(string xml)
        {
            var entries = new List<KiwixEntry>();
            var root = XDocument.Parse(xml).Root;
            if (root == null) return entries;

            var baseUri = new Uri(LibraryBase + "/");

            foreach (var entryEl in root.Elements().Where(e => e.Name.LocalName == "entry"))
            {
                var info = new KiwixEntry();

                foreach (var field in entryEl.Elements())
                {
                    switch (field.Name.LocalName)
                    {
                        case "title":
                            var t = field.Value.Trim();
                            info.Title = t.Length > 0 ? t : "Untitled";
                            break;
                        case "id":
                            var rawId = field.Value.Trim();
                            if (rawId.StartsWith("urn:uuid:", StringComparison.Ordinal)) rawId = rawId.Substring(9);
                            info.ZimId = rawId.Length > 0 ? rawId : null;
                            break;
                        case "summary":
                            info.Summary = field.Value.Trim();
                            break;
                        case "language":
                            info.Language = field.Value.Trim();
                            break;
                        case "category":
                            info.Category = field.Value.Trim();
                            break;
                        case "link":
                            var rel = (string?)field.Attribute("rel") ?? "";
                            var type = (string?)field.Attribute("type") ?? "";
                            var href = (string?)field.Attribute("href") ?? "";
                            var length = (string?)field.Attribute("length");
                            if (href.Length == 0) break;

                            var full = new Uri(baseUri, href).AbsoluteUri;

                            if (type.StartsWith("image/", StringComparison.Ordinal) && info.IconUrl == null)
                            {
                                info.IconUrl = full;
                            }
                            else if ((rel.Contains("acquisition") || type.Contains("zim")) && info.DownloadUrl == null)
                            {
                                if (full.EndsWith(".meta4", StringComparison.Ordinal))
                                    full = full.Substring(0, full.Length - ".meta4".Length);
                                info.DownloadUrl = full;
                                if (long.TryParse(length, NumberStyles.Integer, CultureInfo.InvariantCulture, out var size))
                                    info.SizeBytes = size;
                            }
                            break;
                    }
                }
                entries.Add(info);
            }
            return entries;
        }

        /// <summary>Stable fallback id for catalog entries that report none.</summary>
        public static string FallbackId(string downloadUrl) =>
            "url:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(downloadUrl))).ToLowerInvariant();
    }

    /// <summary>Disk + memory cache for catalog icons.</summary>
    public static class IconCache
    {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Memory = new();

        private static string PathFor(string url)
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url))).ToLowerInvariant();
            return Path.Combine(AppPaths.IconCacheDir, digest + ".img");
        }

        public static async Task<byte[]?> GetAsync(string url)
        {
            if (string.IsNullOrEmpty(url)) return null;
            if (Memory.TryGetValue(url, out var cached)) return cached;

            var path = PathFor(url);
            try
            {
                if (File.Exists(path))
                {
                    var onDisk = await File.ReadAllBytesAsync(path);
                    Memory[url] = onDisk;
                    return onDisk;
                }
            }
            catch (IOException) { }

            try
            {
                var data = await KiwixClient.Http.GetByteArrayAsync(url);
                if (data.Length == 0) return null;
                try
                {
                    var tmp = path + ".tmp";
                    await File.WriteAllBytesAsync(tmp, data);
                    File.Move(tmp, path, overwrite: true);
                }
                catch (IOException) { }
                Memory[url] = data;
                return data;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}

namespace WebArchive.Services
{
    using System.Collections.Concurrent;
    using System.Net;
    using System.Net.Http.Headers;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using Microsoft.UI.Dispatching;
    using WebArchive.Interop;

    public enum DownloadStatus { Queued, Downloading, Paused, Completed, Failed }

    public sealed class DownloadRecord
    {
        public string Id { get; set; } = "";
        public string? ZimId { get; set; }
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
        public string TargetPath { get; set; } = "";
        public string TmpPath { get; set; } = "";
        public long? TotalBytes { get; set; }
        public long DownloadedBytes { get; set; }
        public DownloadStatus Status { get; set; }
        public string? Error { get; set; }
        public long CreatedAt { get; set; }
    }

    public enum StartDownloadKind { Started, InProgress, AlreadyDownloaded }

    public sealed record StartDownloadResult(StartDownloadKind Kind, string? Id, string? Path);

    /// <summary>
    /// Resumable ZIM downloads (pause / resume / cancel), persisted across restarts.
    /// Events are raised on the UI thread.
    /// </summary>
    public sealed class DownloadManager
    {
        public static DownloadManager Instance { get; } = new();

        private const int BlockSize = 256 * 1024;
        private static readonly TimeSpan UiUpdateInterval = TimeSpan.FromMilliseconds(200);
        private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);

        private sealed class Persisted
        {
            public Dictionary<string, DownloadRecord> Downloads { get; set; } = new();
            public Dictionary<string, string> CompletedZimIds { get; set; } = new();
        }

        private sealed class Control
        {
            public CancellationTokenSource Cts { get; } = new();
            public volatile bool Remove;
            public Task? Task;
        }

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        };

        // Downloads can run for hours: no overall timeout, but a 30 s connect and per-read timeout.
        private static readonly HttpClient DownloadHttp = KiwixClient.CreateClient(Timeout.InfiniteTimeSpan);

        private readonly ConcurrentDictionary<string, DownloadRecord> _downloads = new();
        private readonly ConcurrentDictionary<string, Control> _controls = new();
        private readonly object _idsLock = new();
        private Dictionary<string, string> _completedZimIds = new();
        private DispatcherQueue? _ui;
        private Timer? _saveTimer;
        private volatile bool _shuttingDown;

        private DownloadManager() { }

        public event Action<string>? DownloadChanged;
        public event Action<string>? DownloadRemoved;

        public void Initialize(DispatcherQueue uiQueue) => _ui = uiQueue;

        // -------------------------------------------------------------- lifecycle

        public void Load()
        {
            var file = AppPaths.DownloadsFile;
            if (!File.Exists(file)) return;

            Persisted? data;
            try { data = JsonSerializer.Deserialize<Persisted>(File.ReadAllText(file), Json); }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not load downloads state: {ex.Message}");
                return;
            }
            if (data == null) return;

            lock (_idsLock)
            {
                _completedZimIds = data.CompletedZimIds
                    .Where(kv => !string.IsNullOrEmpty(kv.Value) && File.Exists(kv.Value))
                    .ToDictionary(kv => Formatting.NormalizeZimId(kv.Key), kv => kv.Value);
            }

            foreach (var (id, rec) in data.Downloads)
            {
                if (rec.Status == DownloadStatus.Completed)
                {
                    if (!File.Exists(rec.TargetPath)) continue;   // stale entry
                }
                else if (rec.Status == DownloadStatus.Downloading)
                {
                    rec.Status = DownloadStatus.Queued;
                }
                rec.Id = id;
                _downloads[id] = rec;
            }
        }

        public void AutoResumeAll()
        {
            foreach (var rec in _downloads.Values.Where(r => r.Status == DownloadStatus.Queued).ToList())
                LaunchWorker(rec.Id);
        }

        /// <summary>Pauses running downloads so they resume on next start, and saves.</summary>
        public void Shutdown()
        {
            _shuttingDown = true;
            var active = _controls.Values.ToList();
            foreach (var ctl in active) ctl.Cts.Cancel();

            try
            {
                Task.WaitAll(active.Select(c => c.Task).Where(t => t != null).Cast<Task>().ToArray(),
                    TimeSpan.FromMilliseconds(500));
            }
            catch (AggregateException) { }

            // Anything that was running (or waiting) resumes automatically on next start.
            foreach (var rec in _downloads.Values)
            {
                if (rec.Status is DownloadStatus.Downloading or DownloadStatus.Queued)
                    rec.Status = DownloadStatus.Queued;
            }
            SaveNow();
        }

        // ------------------------------------------------------------ persistence

        private void ScheduleSave()
        {
            lock (_idsLock)
            {
                _saveTimer ??= new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
                _saveTimer.Change(SaveInterval, Timeout.InfiniteTimeSpan);
            }
        }

        private void SaveNow()
        {
            try
            {
                Persisted payload;
                lock (_idsLock)
                {
                    payload = new Persisted
                    {
                        Downloads = _downloads.ToDictionary(kv => kv.Key, kv => kv.Value),
                        CompletedZimIds = new Dictionary<string, string>(_completedZimIds),
                    };
                }
                var json = JsonSerializer.Serialize(payload, Json);
                var tmp = AppPaths.DownloadsFile + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, AppPaths.DownloadsFile, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                System.Diagnostics.Debug.WriteLine($"Could not save downloads state: {ex.Message}");
            }
        }

        // ---------------------------------------------------------------- queries

        public IReadOnlyList<DownloadRecord> ListDownloads() =>
            _downloads.Values.OrderBy(r => r.CreatedAt).ToList();

        public DownloadRecord? GetDownload(string? id) =>
            id != null && _downloads.TryGetValue(id, out var rec) ? rec : null;

        public DownloadRecord? FindByZimId(string? zimId)
        {
            var key = Formatting.NormalizeZimId(zimId);
            if (key.Length == 0) return null;
            return _downloads.Values.FirstOrDefault(r =>
                r.Status != DownloadStatus.Completed && Formatting.NormalizeZimId(r.ZimId) == key);
        }

        public string? CompletedPathFor(string? zimId)
        {
            var key = Formatting.NormalizeZimId(zimId);
            if (key.Length == 0) return null;
            lock (_idsLock)
                return _completedZimIds.TryGetValue(key, out var path) && File.Exists(path) ? path : null;
        }

        public void RegisterLocalZim(string? zimId, string path)
        {
            var key = Formatting.NormalizeZimId(zimId);
            if (key.Length == 0 || string.IsNullOrEmpty(path)) return;
            bool changed;
            lock (_idsLock)
            {
                changed = !_completedZimIds.TryGetValue(key, out var existing) || existing != path;
                if (changed) _completedZimIds[key] = path;
            }
            if (changed) ScheduleSave();
        }

        // ---------------------------------------------------------------- control

        public StartDownloadResult StartDownload(
            string zimId, string title, string url, string targetPath, long? totalBytes = null)
        {
            var existingPath = CompletedPathFor(zimId);
            if (existingPath != null)
                return new StartDownloadResult(StartDownloadKind.AlreadyDownloaded, null, existingPath);

            var existing = FindByZimId(zimId);
            if (existing != null)
            {
                if (existing.Status == DownloadStatus.Paused) ResumeDownload(existing.Id);
                return new StartDownloadResult(StartDownloadKind.InProgress, existing.Id, null);
            }

            var id = Guid.NewGuid().ToString("N");
            var rec = new DownloadRecord
            {
                Id = id,
                ZimId = zimId,
                Title = string.IsNullOrEmpty(title) ? Path.GetFileName(targetPath) : title,
                Url = url,
                TargetPath = targetPath,
                TmpPath = targetPath + ".part",
                TotalBytes = totalBytes,
                DownloadedBytes = 0,
                Status = DownloadStatus.Queued,
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            _downloads[id] = rec;
            ScheduleSave();
            EmitChanged(id);
            LaunchWorker(id);
            return new StartDownloadResult(StartDownloadKind.Started, id, null);
        }

        public void ResumeDownload(string id)
        {
            if (!_downloads.TryGetValue(id, out var rec)) return;
            if (rec.Status is not (DownloadStatus.Paused or DownloadStatus.Failed)) return;
            rec.Status = DownloadStatus.Queued;
            rec.Error = null;
            ScheduleSave();
            EmitChanged(id);
            LaunchWorker(id);
        }

        public void PauseDownload(string id)
        {
            if (!_downloads.TryGetValue(id, out var rec)) return;
            if (rec.Status is not (DownloadStatus.Queued or DownloadStatus.Downloading)) return;

            if (_controls.TryGetValue(id, out var ctl))
            {
                ctl.Cts.Cancel();   // the worker marks the record as paused
            }
            else
            {
                rec.Status = DownloadStatus.Paused;
                ScheduleSave();
                EmitChanged(id);
            }
        }

        /// <summary>Stops the download (if running) and removes it, deleting partial data.</summary>
        public void CancelDownload(string id)
        {
            if (!_downloads.ContainsKey(id)) return;

            if (_controls.TryGetValue(id, out var ctl))
            {
                ctl.Remove = true;
                ctl.Cts.Cancel();
            }
            else
            {
                FinalizeRemoval(id);
            }
        }

        private void FinalizeRemoval(string id)
        {
            _controls.TryRemove(id, out _);
            if (_downloads.TryRemove(id, out var rec) && rec.Status != DownloadStatus.Completed)
            {
                try { File.Delete(rec.TmpPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            ScheduleSave();
            _ui?.TryEnqueue(() => DownloadRemoved?.Invoke(id));
        }

        private void EmitChanged(string id) => _ui?.TryEnqueue(() => DownloadChanged?.Invoke(id));

        // ----------------------------------------------------------------- worker

        private void LaunchWorker(string id)
        {
            if (_controls.ContainsKey(id)) return;
            var ctl = new Control();
            if (!_controls.TryAdd(id, ctl)) return;
            ctl.Task = Task.Run(() => WorkerAsync(id, ctl));
        }

        private async Task WorkerAsync(string id, Control ctl)
        {
            if (!_downloads.TryGetValue(id, out var rec)) { _controls.TryRemove(id, out _); return; }

            var ct = ctl.Cts.Token;
            rec.Status = DownloadStatus.Downloading;
            rec.Error = null;
            EmitChanged(id);

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(rec.TargetPath)!);
                long resumeOffset = File.Exists(rec.TmpPath) ? new FileInfo(rec.TmpPath).Length : 0;
                long downloaded = 0;

                for (int attempt = 0; ; attempt++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, rec.Url);
                    if (resumeOffset > 0) request.Headers.Range = new RangeHeaderValue(resumeOffset, null);

                    using var response = await DownloadHttp.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead, ct);

                    // The partial file is already complete or stale: start over once.
                    if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable &&
                        resumeOffset > 0 && attempt == 0)
                    {
                        File.Delete(rec.TmpPath);
                        resumeOffset = 0;
                        continue;
                    }
                    response.EnsureSuccessStatusCode();

                    bool resumed = resumeOffset > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                    long? total;
                    if (resumed)
                    {
                        downloaded = resumeOffset;
                        total = response.Content.Headers.ContentRange?.Length ?? rec.TotalBytes;
                    }
                    else
                    {
                        downloaded = 0;
                        total = response.Content.Headers.ContentLength ?? rec.TotalBytes;
                    }
                    rec.TotalBytes = total;
                    rec.DownloadedBytes = downloaded;

                    await using var input = await response.Content.ReadAsStreamAsync(ct);
                    await using (var output = new FileStream(
                        rec.TmpPath, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write,
                        FileShare.Read, BlockSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        var buffer = new byte[BlockSize];
                        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        var lastUi = DateTime.MinValue;

                        while (true)
                        {
                            ct.ThrowIfCancellationRequested();

                            int n;
                            try
                            {
                                readCts.CancelAfter(ReadTimeout);
                                n = await input.ReadAsync(buffer.AsMemory(0, BlockSize), readCts.Token);
                            }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                            {
                                throw new TimeoutException("The connection timed out.");
                            }
                            if (n == 0) break;

                            await output.WriteAsync(buffer.AsMemory(0, n), ct);
                            downloaded += n;
                            rec.DownloadedBytes = downloaded;

                            var now = DateTime.UtcNow;
                            if (now - lastUi > UiUpdateInterval)
                            {
                                lastUi = now;
                                EmitChanged(id);
                            }
                        }
                    }
                    break;
                }

                if (downloaded == 0) throw new IOException("Downloaded file is empty.");
                if (rec.TotalBytes is long expected && downloaded < expected)
                    throw new IOException($"Incomplete download: got {downloaded} of {expected} bytes");

                File.Move(rec.TmpPath, rec.TargetPath, overwrite: true);
                rec.DownloadedBytes = downloaded;
                rec.Status = DownloadStatus.Completed;
                rec.Error = null;

                lock (_idsLock)
                {
                    var key = Formatting.NormalizeZimId(rec.ZimId);
                    if (key.Length > 0) _completedZimIds[key] = rec.TargetPath;
                }
                try
                {
                    using var archive = ZimArchive.Open(rec.TargetPath);
                    var real = Formatting.NormalizeZimId(archive.Uuid);
                    if (real.Length > 0) lock (_idsLock) _completedZimIds[real] = rec.TargetPath;
                }
                catch (Exception) { /* not readable as ZIM; still a finished download */ }

                _controls.TryRemove(id, out _);
                ScheduleSave();
                EmitChanged(id);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Pause, cancel, or app shutdown.
                _controls.TryRemove(id, out _);
                if (ctl.Remove)
                {
                    FinalizeRemoval(id);
                }
                else if (!_shuttingDown)
                {
                    rec.Status = DownloadStatus.Paused;
                    ScheduleSave();
                    EmitChanged(id);
                }
            }
            catch (Exception ex)
            {
                _controls.TryRemove(id, out _);
                if (ctl.Remove)
                {
                    FinalizeRemoval(id);
                    return;
                }
                rec.Status = DownloadStatus.Failed;
                rec.Error = DescribeError(ex);
                ScheduleSave();
                EmitChanged(id);
            }
        }

        public static string DescribeError(Exception ex)
        {
            switch (ex)
            {
                case HttpRequestException { StatusCode: { } code }:
                    return $"Server returned an error (HTTP {(int)code} " +
                           $"{System.Text.RegularExpressions.Regex.Replace(code.ToString(), "(?<=[a-z])(?=[A-Z])", " ")}).";
                case HttpRequestException http:
                    return $"Couldn't reach the server ({http.InnerException?.Message ?? http.Message}). Check your internet connection.";
                case TimeoutException:
                case TaskCanceledException:
                    return "The connection timed out. Check your internet connection and try again.";
                case UnauthorizedAccessException:
                    return "Permission denied writing to the chosen location.";
                case IOException io when (io.HResult & 0xFFFF) is 0x27 or 0x70:   // ERROR_HANDLE_DISK_FULL / ERROR_DISK_FULL
                    return "Not enough free disk space to finish this download.";
                case IOException io:
                    return $"A file system error occurred: {io.Message}";
                default:
                    return ex.Message;
            }
        }
    }
}
