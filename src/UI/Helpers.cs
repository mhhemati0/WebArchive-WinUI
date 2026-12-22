// UI plumbing: animations, dialogs and pickers, the WebView2 request handler, minimum window size.

namespace WebArchive.Services
{
    using System.Numerics;
    using Microsoft.UI.Composition;
    using Microsoft.UI.Xaml;
    using Microsoft.UI.Xaml.Controls;
    using Microsoft.UI.Xaml.Hosting;
    using Microsoft.UI.Xaml.Media;

    /// <summary>Small composition animations and dialog styling shared across the app.</summary>
    internal static class Motion
    {
        private const float DialogRadius = 12f;
        private const double ButtonRadius = 6;

        /// <summary>Fade in while sliding up a few pixels (used for pages).</summary>
        public static void FadeIn(UIElement element, int milliseconds = 200)
        {
            try
            {
                var visual = ElementCompositionPreview.GetElementVisual(element);
                var c = visual.Compositor;
                var fade = c.CreateScalarKeyFrameAnimation();
                fade.InsertKeyFrame(0f, 0f);
                fade.InsertKeyFrame(1f, 1f, c.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f)));
                fade.Duration = TimeSpan.FromMilliseconds(milliseconds);
                visual.StartAnimation("Opacity", fade);
            }
            catch (Exception) { /* animation is cosmetic */ }
        }

        /// <summary>
        /// Rounds the opened dialog on all four sides using plain XAML properties on its template parts
        /// (no composition clip or animation: those made the dialog's buttons stop reacting).
        /// </summary>
        public static void RoundDialog(ContentDialog dialog)
        {
            const double r = DialogRadius;
            try
            {
                if (FindByName(dialog, "BackgroundElement") is Border bg) bg.CornerRadius = new CornerRadius(r);

                // Buttons keep one equal radius on all four corners.
                foreach (var name in new[] { "PrimaryButton", "SecondaryButton", "CloseButton" })
                    if (FindByName(dialog, name) is Button b) b.CornerRadius = new CornerRadius(ButtonRadius);
            }
            catch (Exception) { /* cosmetic only */ }
        }

        public static DependencyObject? FindByName(DependencyObject root, string name)
        {
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement fe && fe.Name == name) return child;
                var found = FindByName(child, name);
                if (found != null) return found;
            }
            return null;
        }
    }
}

namespace WebArchive.Services
{
    using System.ComponentModel;
    using System.Runtime.CompilerServices;
    using Microsoft.UI.Xaml;
    using Microsoft.UI.Xaml.Controls;
    using Microsoft.UI.Xaml.Media;
    using Microsoft.UI.Xaml.Media.Imaging;
    using Windows.Storage.Pickers;
    using WinRT.Interop;

    /// <summary>Minimal INotifyPropertyChanged base for the view-models.</summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        protected void RaiseChanged(string name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }
    }

    public static class ImageHelper
    {
        /// <summary>Decodes PNG/JPEG/ICO bytes into a BitmapImage. Must run on the UI thread.</summary>
        public static BitmapImage? FromBytes(byte[]? data)
        {
            if (data == null || data.Length == 0) return null;
            try
            {
                var image = new BitmapImage();
                using var stream = new MemoryStream(data, writable: false).AsRandomAccessStream();
                image.SetSource(stream);
                return image;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// WinUI allows only one ContentDialog at a time. This queues dialogs so callers can simply
    /// await them, wherever in the app they are raised.
    /// </summary>
    public static class DialogService
    {
        private static readonly SemaphoreSlim Gate = new(1, 1);

        public static async Task<ContentDialogResult> ShowAsync(ContentDialog dialog)
        {
            await Gate.WaitAsync();
            try
            {
                dialog.XamlRoot ??= App.MainWindow?.Content.XamlRoot;
                if (dialog.XamlRoot == null) return ContentDialogResult.None;
                // Follow the app's theme setting (Light / Dark / System) even though dialogs live in a popup layer.
                if (App.MainWindow?.Content is FrameworkElement root) dialog.RequestedTheme = root.RequestedTheme;
                dialog.CornerRadius = new CornerRadius(12);
                dialog.Opened += (d, _) => Motion.RoundDialog(d);
                return await dialog.ShowAsync();
            }
            finally
            {
                Gate.Release();
            }
        }

        public static Task<ContentDialogResult> ShowMessageAsync(string title, string message)
        {
            var dialog = new ContentDialog
            {
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                CloseButtonText = "OK",
                DefaultButton = ContentDialogButton.Close,
            };
            return ShowAsync(dialog);
        }

        /// <summary>"Open in Default Browser?" prompt used for links that leave the archive.</summary>
        public static async Task PromptExternalBrowserAsync(string uri)
        {
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = "HTML links cannot be displayed inside the application.\n\nDo you want to open this page in your web browser?",
                TextWrapping = TextWrapping.Wrap,
            });
            body.Children.Add(new TextBlock
            {
                Text = "URL: " + uri,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Opacity = 0.8,
            });

            var dialog = new ContentDialog
            {
                Title = "Open in Default Browser?",
                Content = body,
                PrimaryButtonText = "Open Browser",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
            };

            if (await ShowAsync(dialog) != ContentDialogResult.Primary) return;
            try
            {
                if (Uri.TryCreate(uri, UriKind.Absolute, out var target))
                    await Windows.System.Launcher.LaunchUriAsync(target);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to launch default browser: {ex.Message}");
            }
        }
    }

    public static class Pickers
    {
        public static async Task<string?> PickFolderAsync()
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.Downloads };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(App.MainWindow));
            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
    }
}

namespace WebArchive.Services
{
    using System.Globalization;
    using Microsoft.Web.WebView2.Core;
    using WebArchive.Interop;

    /// <summary>
    /// One shared WebView2 environment (archives are served from https://&lt;id&gt;.zim.local/) and the request
    /// handler that serves archive content to it - the equivalent of the WebKit URI scheme
    /// handler in the GTK version.
    /// </summary>
    public static class WebViewHost
    {
        private const long MaxRangeChunk = 8L * 1024 * 1024;

        private static Task<CoreWebView2Environment>? _env;

        public static Task<CoreWebView2Environment> GetEnvironmentAsync() => _env ??= CreateAsync();

        private static async Task<CoreWebView2Environment> CreateAsync()
        {
            var options = new CoreWebView2EnvironmentOptions();
            return await CoreWebView2Environment.CreateWithOptionsAsync(null, AppPaths.WebViewDataDir, options);
        }

        /// <summary>Serves a request for an archive host. Runs the libzim read off the UI thread.</summary>
        public static async void HandleRequest(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            var deferral = e.GetDeferral();
            try
            {
                var uri = e.Request.Uri;
                string? range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;

                var result = await Task.Run(() => Read(uri, range));
                if (result.Status >= 400)
                    Log.Write($"zim {result.Status} {uri}{(range != null ? " [" + range + "]" : "")} ({result.Body?.Length ?? 0} bytes)");
                e.Response = sender.Environment.CreateWebResourceResponse(
                    result.Body == null ? null : new MemoryStream(result.Body, writable: false).AsRandomAccessStream(),
                    result.Status, result.Reason, result.Headers);
            }
            catch (Exception ex)
            {
                e.Response = sender.Environment.CreateWebResourceResponse(
                    null, 500, "Internal Server Error", "Content-Type: text/plain\r\nAccess-Control-Allow-Origin: *");
                Log.Write($"zim handler FAILED for {e.Request.Uri}: {ex}");
            }
            finally
            {
                deferral.Complete();
            }
        }

        private sealed record Result(int Status, string Reason, string Headers, byte[]? Body);

        private static Result Error(int status, string reason) =>
            new(status, reason, "Content-Type: text/plain\r\nAccess-Control-Allow-Origin: *", null);

        private static Result Read(string uri, string? rangeHeader)
        {
            if (!ZimUri.TryParse(uri, out var archiveId, out var entryPath))
                return Error(400, "Bad Request");

            var archive = ZimService.Instance.Find(archiveId);
            if (archive == null) return Error(404, "Archive is not open");

            try
            {
                ZimItem? item;
                bool partial = false;
                long start = 0, end = 0, total = 0;

                if (TryParseRange(rangeHeader, out var rs, out var re))
                {
                    // Need the size for "bytes=-N" suffix ranges and for clamping.
                    var probe = archive.ReadItem(entryPath, 0, 0);
                    if (probe == null) return Error(404, "Not Found");
                    total = probe.TotalSize;

                    if (rs < 0) { start = Math.Max(0, total - re); end = total - 1; }
                    else { start = rs; end = re < 0 ? total - 1 : Math.Min(re, total - 1); }
                    end = Math.Min(end, start + MaxRangeChunk - 1);

                    if (total == 0 || start >= total)
                    {
                        return new Result(416, "Range Not Satisfiable",
                            $"Content-Range: bytes */{total}\r\nAccess-Control-Allow-Origin: *", null);
                    }

                    item = archive.ReadItem(entryPath, start, end - start + 1);
                    partial = true;
                }
                else
                {
                    item = archive.ReadItem(entryPath);
                    if (item != null) total = item.TotalSize;
                }

                if (item == null) return Error(404, "Not Found");

                var mime = WithCharset(item.MimeType);
                var headers =
                    $"Content-Type: {mime}\r\n" +
                    $"Content-Length: {item.Data.Length.ToString(CultureInfo.InvariantCulture)}\r\n" +
                    "Accept-Ranges: bytes\r\n" +
                    "Access-Control-Allow-Origin: *";

                if (partial)
                {
                    headers += $"\r\nContent-Range: bytes {start}-{start + item.Data.Length - 1}/{total}";
                    return new Result(206, "Partial Content", headers, item.Data);
                }
                return new Result(200, "OK", headers, item.Data);
            }
            catch (ZimException ex)
            {
                return Error(500, ex.Message.Replace('\r', ' ').Replace('\n', ' '));
            }
        }

        private static string WithCharset(string mime)
        {
            if (string.IsNullOrEmpty(mime)) return "application/octet-stream";
            if (mime.Contains("charset", StringComparison.OrdinalIgnoreCase)) return mime;
            var m = mime.ToLowerInvariant();
            bool text = m.StartsWith("text/") || m == "application/javascript" || m == "application/json" ||
                        m == "application/xml" || m == "image/svg+xml";
            return text ? mime + "; charset=utf-8" : mime;
        }

        /// <summary>
        /// Parses "bytes=a-b", "bytes=a-" (end = -1) and "bytes=-n" (start = -1, end = n).
        /// </summary>
        private static bool TryParseRange(string? header, out long start, out long end)
        {
            start = end = 0;
            if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                return false;

            var spec = header.Substring(6).Split(',')[0].Trim();
            int dash = spec.IndexOf('-');
            if (dash < 0) return false;

            var a = spec.Substring(0, dash);
            var b = spec.Substring(dash + 1);
            if (a.Length == 0)
            {
                if (!long.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out end)) return false;
                start = -1;
                return true;
            }
            if (!long.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out start)) return false;
            if (b.Length == 0) { end = -1; return true; }
            return long.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out end);
        }
    }
}

namespace WebArchive
{
    using System.Runtime.InteropServices;

    /// <summary>Enforces a minimum window size (WinUI 3 has no MinWidth for windows).</summary>
    internal sealed class WindowMinSize
    {
        private const uint WM_GETMINMAXINFO = 0x0024;

        private delegate IntPtr SubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
            UIntPtr id, UIntPtr refData);

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MINMAXINFO
        {
            public POINT Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
        }

        [DllImport("comctl32.dll")]
        private static extern bool SetWindowSubclass(IntPtr hWnd, SubclassProc proc, UIntPtr id, UIntPtr refData);

        [DllImport("comctl32.dll")]
        private static extern IntPtr DefSubclassProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        /// <summary>DPI scale factor of the window (1.0 = 96 dpi).</summary>
        public static double GetScale(IntPtr hwnd)
        {
            uint dpi = GetDpiForWindow(hwnd);
            return dpi == 0 ? 1.0 : dpi / 96.0;
        }

        private readonly SubclassProc _proc;   // keep alive
        private readonly int _minWidthDip, _minHeightDip;

        public WindowMinSize(IntPtr hwnd, int minWidthDip, int minHeightDip)
        {
            _minWidthDip = minWidthDip;
            _minHeightDip = minHeightDip;
            _proc = Proc;
            SetWindowSubclass(hwnd, _proc, (UIntPtr)1, UIntPtr.Zero);
        }

        private IntPtr Proc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
        {
            if (msg == WM_GETMINMAXINFO)
            {
                double scale = GetDpiForWindow(hWnd) / 96.0;
                var info = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                info.MinTrackSize.X = (int)(_minWidthDip * scale);
                info.MinTrackSize.Y = (int)(_minHeightDip * scale);
                Marshal.StructureToPtr(info, lParam, false);
            }
            return DefSubclassProc(hWnd, msg, wParam, lParam);
        }
    }
}
