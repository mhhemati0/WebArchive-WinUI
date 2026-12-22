// Small shared helpers: file locations, logging, size formatting, Windows notifications.

namespace WebArchive.Services
{
    /// <summary>Per-user locations for settings, caches and the WebView2 profile.</summary>
    internal static class AppPaths
    {
        public static string DataDir { get; } = Ensure(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WebArchive"));

        public static string StateFile => Path.Combine(DataDir, "library-state.json");

        public static string DownloadsFile => Path.Combine(DataDir, "downloads.json");

        public static string IconCacheDir { get; } = Ensure(Path.Combine(DataDir, "cache", "icons"));

        public static string WebViewDataDir { get; } = Ensure(Path.Combine(DataDir, "WebView2"));

        private static string Ensure(string path)
        {
            Directory.CreateDirectory(path);
            return path;
        }
    }
}

namespace WebArchive.Services
{
    /// <summary>Tiny file logger: %LOCALAPPDATA%\WebArchive\log.txt (rotated at 512 KB).</summary>
    internal static class Log
    {
        private static readonly object Gate = new();

        public static string FilePath => Path.Combine(AppPaths.DataDir, "log.txt");

        public static void Write(string message)
        {
            try
            {
                lock (Gate)
                {
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                    File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff}  {message}{Environment.NewLine}");
                }
            }
            catch (Exception) { /* logging must never break the app */ }
        }
    }
}

namespace WebArchive.Services
{
    using System.Globalization;

    internal static class Formatting
    {
        /// <summary>"1.5 GB", "320 B", ... or "Unknown size" for null/zero.</summary>
        public static string FormatByteSize(long? numBytes)
        {
            if (numBytes is null or <= 0) return "Unknown size";

            double size = numBytes.Value;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            for (int i = 0; i < units.Length; i++)
            {
                if (size < 1024 || i == units.Length - 1)
                {
                    return i == 0
                        ? $"{(int)size} B"
                        : string.Format(CultureInfo.CurrentCulture, "{0:0.0} {1}", size, units[i]);
                }
                size /= 1024;
            }
            return "Unknown size";
        }

        /// <summary>Normalizes a ZIM / catalog id so "urn:uuid:ABC-DEF" and "abcdef" compare equal.</summary>
        public static string NormalizeZimId(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return "";
            id = id.Trim();
            if (id.StartsWith("urn:uuid:", StringComparison.OrdinalIgnoreCase)) id = id.Substring(9);
            return id.Replace("-", "").ToLowerInvariant();
        }
    }
}

namespace WebArchive.Services
{
    using Microsoft.Windows.AppNotifications;
    using Microsoft.Windows.AppNotifications.Builder;

    /// <summary>Windows toast notifications (download finished). Failing to register never breaks the app.</summary>
    internal static class Notifier
    {
        private static bool _ready;

        public static void Init()
        {
            try
            {
                AppNotificationManager.Default.Register();
                _ready = true;
            }
            catch (Exception ex)
            {
                Log.Write($"Notifications unavailable: {ex.Message}");
            }
        }

        public static void Show(string title, string text)
        {
            if (!_ready) return;
            try
            {
                var notification = new AppNotificationBuilder().AddText(title).AddText(text).BuildNotification();
                AppNotificationManager.Default.Show(notification);
            }
            catch (Exception ex)
            {
                Log.Write($"Notification failed: {ex.Message}");
            }
        }

        public static void Shutdown()
        {
            if (!_ready) return;
            try { AppNotificationManager.Default.Unregister(); } catch (Exception) { }
            _ready = false;
        }
    }
}
