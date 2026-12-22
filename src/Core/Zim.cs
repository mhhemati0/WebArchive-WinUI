// Everything libzim: the native bridge (P/Invoke), the archive wrapper, archive URIs and the open-archive cache.

namespace WebArchive.Interop
{
    using System.Runtime.InteropServices;
    using Microsoft.Win32.SafeHandles;

    /// <summary>Owns a native zim::Archive* and closes it when released.</summary>
    public sealed class ZimArchiveHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ZimArchiveHandle() : base(ownsHandle: true) { }

        protected override bool ReleaseHandle()
        {
            ZimNative.zb_close(handle);
            return true;
        }
    }

    /// <summary>Raw P/Invoke declarations for ZimBridge.dll (see native/zim_bridge.h).</summary>
    internal static class ZimNative
    {
        private const string Lib = "ZimBridge";

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern ZimArchiveHandle zb_open(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string path, [Out] byte[] err, int errLen);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void zb_close(IntPtr archive);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern void zb_free(IntPtr p);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int zb_uuid(ZimArchiveHandle archive, [Out] byte[] buf, int bufLen);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int zb_main_title(ZimArchiveHandle archive, [Out] byte[] buf, int bufLen);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint zb_article_count(ZimArchiveHandle archive);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern uint zb_media_count(ZimArchiveHandle archive);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int zb_has_fulltext_index(ZimArchiveHandle archive);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int zb_get_metadata(
            ZimArchiveHandle archive, [MarshalAs(UnmanagedType.LPUTF8Str)] string key,
            out IntPtr data, out long size);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int zb_get_illustration(
            ZimArchiveHandle archive, uint size, out IntPtr data, out long len);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int zb_read_item(
            ZimArchiveHandle archive, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            long offset, long length, [Out] byte[] mime, int mimeLen, out long totalSize,
            out IntPtr data, out long dataLen, [Out] byte[] err, int errLen);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int zb_search(
            ZimArchiveHandle archive, [MarshalAs(UnmanagedType.LPUTF8Str)] string query, int maxResults,
            out IntPtr data, out long len, [Out] byte[] err, int errLen);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        internal static extern int zb_random_entry(
            ZimArchiveHandle archive, [Out] byte[] path, int pathLen, [Out] byte[] err, int errLen);
    }
}

namespace WebArchive.Interop
{
    using System.Runtime.InteropServices;
    using System.Text;

    public sealed class ZimException : Exception
    {
        public ZimException(string message, Exception? inner = null) : base(message, inner) { }
    }

    /// <summary>A (slice of an) item read from a ZIM archive.</summary>
    public sealed record ZimItem(string MimeType, long TotalSize, byte[] Data);

    public sealed record ZimSearchHit(string Path, string Title);

    /// <summary>Managed wrapper around one open libzim archive. Reads are thread-safe.</summary>
    public sealed class ZimArchive : IDisposable
    {
        private readonly ZimArchiveHandle _handle;

        public string FilePath { get; }

        private ZimArchive(string path, ZimArchiveHandle handle)
        {
            FilePath = path;
            _handle = handle;
        }

        public static ZimArchive Open(string path)
        {
            var err = new byte[1024];
            ZimArchiveHandle handle;
            try
            {
                handle = ZimNative.zb_open(path, err, err.Length);
            }
            catch (DllNotFoundException ex)
            {
                throw new ZimException(
                    "ZimBridge.dll (the native libzim wrapper) was not found next to the app. " +
                    "Build the native\\ project first - see README.md.", ex);
            }
            catch (BadImageFormatException ex)
            {
                throw new ZimException(
                    "ZimBridge.dll was built for a different CPU architecture than this app.", ex);
            }

            if (handle.IsInvalid)
            {
                handle.Dispose();
                var message = Utf8(err);
                throw new ZimException(message.Length > 0 ? message : "Could not open the ZIM file.");
            }
            return new ZimArchive(path, handle);
        }

        public void Dispose() => _handle.Dispose();

        // ------------------------------------------------------------------ info

        public string? Uuid => GetString((b, l) => ZimNative.zb_uuid(_handle, b, l));

        public string? MainEntryTitle => GetString((b, l) => ZimNative.zb_main_title(_handle, b, l));

        public uint ArticleCount => ZimNative.zb_article_count(_handle);

        public uint MediaCount => ZimNative.zb_media_count(_handle);

        public bool HasFulltextIndex => ZimNative.zb_has_fulltext_index(_handle) != 0;

        /// <summary>Returns null when the metadata key does not exist.</summary>
        public string? GetMetadata(string key)
        {
            if (ZimNative.zb_get_metadata(_handle, key, out var p, out var len) != 1)
                return null;
            return Encoding.UTF8.GetString(TakeBuffer(p, len));
        }

        /// <summary>Returns the illustration (usually a PNG) of the given pixel size, or null.</summary>
        public byte[]? GetIllustration(uint size)
        {
            if (ZimNative.zb_get_illustration(_handle, size, out var p, out var len) != 1)
                return null;
            return TakeBuffer(p, len);
        }

        // ----------------------------------------------------------------- items

        /// <summary>
        /// Reads the entry at <paramref name="entryPath"/> (empty = main page), following
        /// redirects. Returns null when it does not exist.
        /// </summary>
        public ZimItem? ReadItem(string? entryPath, long offset = 0, long length = -1)
        {
            var mime = new byte[256];
            var err = new byte[1024];
            int rc = ZimNative.zb_read_item(_handle, entryPath ?? "", offset, length,
                mime, mime.Length, out long total, out IntPtr data, out long dataLen, err, err.Length);

            if (rc == 0) return null;
            if (rc < 0) throw new ZimException(Utf8(err));
            return new ZimItem(Utf8(mime), total, TakeBuffer(data, dataLen));
        }

        // ---------------------------------------------------------------- search

        /// <summary>Full-text search (libzim/Xapian). Throws ZimException if the archive has no index.</summary>
        public IReadOnlyList<ZimSearchHit> Search(string query, int maxResults)
        {
            var err = new byte[1024];
            int rc = ZimNative.zb_search(_handle, query, maxResults, out var p, out var len, err, err.Length);
            if (rc < 0) throw new ZimException(Utf8(err));

            var hits = new List<ZimSearchHit>(rc);
            var bytes = TakeBuffer(p, len);
            int pos = 0;
            for (int i = 0; i < rc && pos < bytes.Length; i++)
            {
                int e1 = Array.IndexOf(bytes, (byte)0, pos);
                if (e1 < 0) break;
                string path = Encoding.UTF8.GetString(bytes, pos, e1 - pos);
                pos = e1 + 1;

                int e2 = Array.IndexOf(bytes, (byte)0, pos);
                if (e2 < 0) break;
                string title = Encoding.UTF8.GetString(bytes, pos, e2 - pos);
                pos = e2 + 1;

                hits.Add(new ZimSearchHit(path, title));
            }
            return hits;
        }

        /// <summary>Path of a random article, or null if there is none. Needs the current ZimBridge.dll.</summary>
        public string? RandomEntryPath()
        {
            var path = new byte[2048];
            var err = new byte[1024];
            int rc = ZimNative.zb_random_entry(_handle, path, path.Length, err, err.Length);
            if (rc < 0) throw new ZimException(Utf8(err));
            return rc == 0 ? null : Utf8(path);
        }

        // --------------------------------------------------------------- helpers

        private static string Utf8(byte[] buf)
        {
            int n = Array.IndexOf(buf, (byte)0);
            if (n < 0) n = buf.Length;
            return Encoding.UTF8.GetString(buf, 0, n);
        }

        /// <summary>Copies a malloc'd native buffer into managed memory and frees it.</summary>
        private static byte[] TakeBuffer(IntPtr p, long len)
        {
            try
            {
                var bytes = new byte[len];
                if (len > 0) Marshal.Copy(p, bytes, 0, checked((int)len));
                return bytes;
            }
            finally
            {
                if (p != IntPtr.Zero) ZimNative.zb_free(p);
            }
        }

        private static string? GetString(Func<byte[], int, int> call)
        {
            var buf = new byte[512];
            int n = call(buf, buf.Length);
            if (n < 0) return null;
            if (n >= buf.Length)
            {
                buf = new byte[n + 1];
                n = call(buf, buf.Length);
                if (n < 0) return null;
            }
            return Encoding.UTF8.GetString(buf, 0, Math.Min(n, buf.Length));
        }
    }
}

namespace WebArchive.Services
{
    using System.Security.Cryptography;
    using System.Text;

    /// <summary>
    /// Helpers for the virtual addresses the WebView loads: https://&lt;archive-id&gt;.zim.local/&lt;entry path&gt;.
    /// The host never resolves - every request to it is answered by the app from the ZIM file.
    /// The archive id is derived from the file path, so bookmarks and history stay valid
    /// across app restarts. (Root-relative links inside articles keep working because the
    /// archive id is part of the host, not of the path.)
    /// </summary>
    internal static class ZimUri
    {
        public const string HostSuffix = ".zim.local";

        /// <summary>WebResourceRequested filter that matches every archive host.</summary>
        public const string RequestFilter = "https://*.zim.local/*";

        private const string Https = "https://";

        public static string ArchiveIdFor(string zimPath)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(zimPath.ToLowerInvariant()));
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();   // 16 hex chars, valid host label
        }

        /// <summary>Splits "https://host/rest" into host and everything after the first slash.</summary>
        private static bool TrySplit(string? uri, out string host, out string rest)
        {
            host = rest = "";
            if (uri == null || !uri.StartsWith(Https, StringComparison.OrdinalIgnoreCase)) return false;

            var afterScheme = uri.Substring(Https.Length);
            int end = afterScheme.IndexOfAny(new[] { '/', '?', '#' });
            host = (end < 0 ? afterScheme : afterScheme.Substring(0, end)).ToLowerInvariant();
            rest = end < 0 ? "" : afterScheme.Substring(end);
            return host.EndsWith(HostSuffix, StringComparison.Ordinal);
        }

        public static bool IsZim(string? uri) => TrySplit(uri, out _, out _);

        /// <summary>Builds https://id.zim.local/path with every path segment percent-encoded.</summary>
        public static string Build(string archiveId, string? entryPath = "")
        {
            var path = entryPath ?? "";
            var encoded = string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
            return $"{Https}{archiveId}{HostSuffix}/{encoded}";
        }

        /// <summary>The decoded entry path of an archive URI (no leading slash, no query/fragment).</summary>
        public static string EntryPath(string uri)
        {
            TryParse(uri, out _, out var path);
            return path;
        }

        public static bool TryParse(string uri, out string archiveId, out string entryPath)
        {
            archiveId = "";
            entryPath = "";
            if (!TrySplit(uri, out var host, out var rest)) return false;

            archiveId = host.Substring(0, host.Length - HostSuffix.Length);

            int cut = rest.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0) rest = rest.Substring(0, cut);
            if (rest.StartsWith('/')) rest = rest.Substring(1);

            try { entryPath = Uri.UnescapeDataString(rest); }
            catch (UriFormatException) { entryPath = rest; }
            return true;
        }
    }
}

namespace WebArchive.Services
{
    using System.Globalization;
    using WebArchive.Interop;

    public sealed record ZimMeta(string Title, byte[]? Icon);

    public sealed record ZimFileInfo(
        string Name, string DisplayName, string Path, string SizeText, byte[]? Icon, string? Id);

    public sealed class ZimDetails
    {
        public string Title { get; set; } = "";
        public string Location { get; set; } = "";
        public string Path { get; set; } = "";
        public string Date { get; set; } = "N/A";
        public string Lang { get; set; } = "N/A";
        public string Size { get; set; } = "Unknown size";
        public string Name { get; set; } = "";
        public string Id { get; set; } = "N/A";
        public string Description { get; set; } = "N/A";
        public string ArticleCount { get; set; } = "N/A";
        public string MediaCount { get; set; } = "N/A";
        public string Creator { get; set; } = "N/A";
        public string Publisher { get; set; } = "N/A";
        public string Tags { get; set; } = "N/A";
        public byte[]? Icon { get; set; }
    }

    /// <summary>
    /// Owns the open libzim archives. Tabs "acquire" an archive while they show it; the
    /// native file handle is released as soon as the last user lets go, so ZIM files are not
    /// kept locked while the app is idle.
    /// </summary>
    public sealed class ZimService
    {
        public static ZimService Instance { get; } = new();

        private sealed class Lease
        {
            public required ZimArchive Archive { get; init; }
            public int Count { get; set; }
        }

        private readonly object _gate = new();
        private readonly Dictionary<string, Lease> _open = new();

        private ZimService() { }

        public static string ArchiveIdFor(string zimPath) => ZimUri.ArchiveIdFor(zimPath);

        /// <summary>Opens (or re-uses) the archive. Pair every call with <see cref="Release"/>.</summary>
        public ZimArchive Acquire(string zimPath)
        {
            var id = ZimUri.ArchiveIdFor(zimPath);
            lock (_gate)
            {
                if (_open.TryGetValue(id, out var lease))
                {
                    lease.Count++;
                    return lease.Archive;
                }
            }

            // Opening a big ZIM is slow: do it outside the lock so other archives (and the
            // request handler's Find) are never blocked behind it.
            var opened = ZimArchive.Open(zimPath);
            lock (_gate)
            {
                if (_open.TryGetValue(id, out var lease))     // someone else won the race
                {
                    lease.Count++;
                    opened.Dispose();
                    return lease.Archive;
                }
                _open[id] = new Lease { Archive = opened, Count = 1 };
                return opened;
            }
        }

        public void Release(string zimPath)
        {
            var id = ZimUri.ArchiveIdFor(zimPath);
            lock (_gate)
            {
                if (_open.TryGetValue(id, out var lease) && --lease.Count <= 0)
                {
                    _open.Remove(id);
                    lease.Archive.Dispose();
                }
            }
        }

        /// <summary>Looks up an archive that some tab currently has open (used by the zim:// handler).</summary>
        public ZimArchive? Find(string archiveId)
        {
            lock (_gate)
                return _open.TryGetValue(archiveId, out var lease) ? lease.Archive : null;
        }

        // ---------------------------------------------------------------- metadata

        public static string DisplayName(string zimPath) => Path.GetFileNameWithoutExtension(zimPath);

        public ZimMeta GetMetadata(string zimPath)
        {
            var title = DisplayName(zimPath);
            byte[]? icon = null;
            try
            {
                var archive = Acquire(zimPath);
                try
                {
                    var raw = archive.GetMetadata("Title");
                    if (raw != null)
                    {
                        if (!string.IsNullOrWhiteSpace(raw)) title = raw.Trim();
                    }
                    else
                    {
                        var mainTitle = archive.MainEntryTitle;
                        if (!string.IsNullOrEmpty(mainTitle) &&
                            !mainTitle.Equals("mainpage", StringComparison.OrdinalIgnoreCase))
                            title = mainTitle;
                    }
                    icon = archive.GetIllustration(48);
                }
                finally { Release(zimPath); }
            }
            catch (Exception) { /* keep the file name */ }
            return new ZimMeta(title, icon);
        }

        public ZimDetails GetFullDetails(string zimPath)
        {
            var d = new ZimDetails
            {
                Title = DisplayName(zimPath),
                Location = Path.GetDirectoryName(zimPath) ?? "",
                Path = zimPath,
                Name = DisplayName(zimPath),
            };
            try
            {
                var info = new FileInfo(zimPath);
                if (info.Exists)
                {
                    double mb = info.Length / (1024.0 * 1024.0);
                    d.Size = mb >= 1024
                        ? string.Format(CultureInfo.CurrentCulture, "{0:0.0} GB", mb / 1024)
                        : string.Format(CultureInfo.CurrentCulture, "{0:0.0} MB", mb);
                }

                var archive = Acquire(zimPath);
                try
                {
                    d.Id = archive.Uuid ?? "N/A";
                    d.ArticleCount = archive.ArticleCount.ToString(CultureInfo.CurrentCulture);
                    d.MediaCount = archive.MediaCount.ToString(CultureInfo.CurrentCulture);

                    string? Meta(string key)
                    {
                        try
                        {
                            var v = archive.GetMetadata(key);
                            return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
                        }
                        catch { return null; }
                    }

                    d.Title = Meta("Title") ?? d.Title;
                    d.Date = Meta("Date") ?? d.Date;
                    d.Description = Meta("Description") ?? d.Description;
                    d.Creator = Meta("Creator") ?? d.Creator;
                    d.Publisher = Meta("Publisher") ?? d.Publisher;
                    d.Name = Meta("Name") ?? d.Name;
                    d.Lang = Meta("Language") ?? Meta("lang") ?? d.Lang;

                    var tags = Meta("Tags") ?? Meta("Keywords");
                    if (tags != null) d.Tags = tags.Replace(";", " \u2022 ");

                    d.Icon = archive.GetIllustration(48);
                }
                finally { Release(zimPath); }
            }
            catch (Exception) { /* return what we have */ }
            return d;
        }

        // ---------------------------------------------------------- library folder

        public Task<List<ZimFileInfo>> ScanLibraryFolderAsync(string folder) => Task.Run(() =>
        {
            var results = new List<ZimFileInfo>();
            try
            {
                if (!Directory.Exists(folder)) return results;

                var files = Directory.EnumerateFiles(folder)
                    .Where(f => f.EndsWith(".zim", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

                var list = files.ToList();
                var infos = new ZimFileInfo[list.Count];
                Parallel.For(0, list.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 },
                    i => infos[i] = CollectFileInfo(list[i]));
                results.AddRange(infos);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return results;
        });

        private ZimFileInfo CollectFileInfo(string file)
        {
            string sizeText;
            try
            {
                double mb = new FileInfo(file).Length / (1024.0 * 1024.0);
                sizeText = mb >= 1024
                    ? string.Format(CultureInfo.CurrentCulture, "{0:0.00} GB", mb / 1024)
                    : string.Format(CultureInfo.CurrentCulture, "{0:0.0} MB", mb);
            }
            catch (IOException) { sizeText = "Unknown size"; }

            string title = DisplayName(file);
            byte[]? icon = null;
            string? id = null;
            try
            {
                var archive = Acquire(file);
                try
                {
                    var raw = archive.GetMetadata("Title");
                    if (raw != null)
                    {
                        if (!string.IsNullOrWhiteSpace(raw)) title = raw.Trim();
                    }
                    else
                    {
                        var mainTitle = archive.MainEntryTitle;
                        if (!string.IsNullOrEmpty(mainTitle) &&
                            !mainTitle.Equals("mainpage", StringComparison.OrdinalIgnoreCase))
                            title = mainTitle;
                    }
                    icon = archive.GetIllustration(48);
                    id = archive.Uuid;
                }
                finally { Release(file); }
            }
            catch (Exception) { /* unreadable ZIM: list it by file name */ }

            return new ZimFileInfo(Path.GetFileName(file), title, file, sizeText, icon, id);
        }
    }
}
