using System.Collections.ObjectModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WebArchive.Services;
using WebArchive.ViewModels;

namespace WebArchive.Views;

/// <summary>All downloads (queued, running, paused, finished) as a normal tab page.</summary>
public sealed partial class DownloadsPage : UserControl
{
    private readonly DownloadManager _manager = DownloadManager.Instance;

    public ObservableCollection<DownloadRowViewModel> Rows { get; } = new();

    /// <summary>The user asked to open a finished download (zim path).</summary>
    public event Action<string>? OpenRequested;

    private readonly Dictionary<string, (long Bytes, DateTime At, double Speed)> _speed = new();

    public DownloadsPage()
    {
        InitializeComponent();

        foreach (var rec in _manager.ListDownloads()) AddOrUpdate(rec.Id);
        UpdateEmptyState();

        _manager.DownloadChanged += OnChanged;
        _manager.DownloadRemoved += OnRemoved;
        Unloaded += (_, _) =>
        {
            _manager.DownloadChanged -= OnChanged;
            _manager.DownloadRemoved -= OnRemoved;
        };
    }

    private void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e) =>
        ContentPanel.Width = Math.Max(0, Math.Min(760, e.NewSize.Width - 32));

    private void UpdateEmptyState() =>
        EmptyPanel.Visibility = Rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnChanged(string id)
    {
        AddOrUpdate(id);
        ApplySpeed(id);
        UpdateEmptyState();
    }

    private void OnRemoved(string id)
    {
        var row = Rows.FirstOrDefault(r => r.Id == id);
        if (row != null) Rows.Remove(row);
        UpdateEmptyState();
    }

    private void AddOrUpdate(string id)
    {
        var rec = _manager.GetDownload(id);
        if (rec == null) return;

        var row = Rows.FirstOrDefault(r => r.Id == id);
        if (row == null)
        {
            row = new DownloadRowViewModel(id);
            Rows.Add(row);
        }
        row.Refresh(rec);
    }

    /// <summary>Adds "4.2 MB/s · 3 min left" to the subtitle of a running download.</summary>
    private void ApplySpeed(string id)
    {
        var rec = _manager.GetDownload(id);
        var row = Rows.FirstOrDefault(r => r.Id == id);
        if (rec == null || row == null) return;
        if (rec.Status != DownloadStatus.Downloading)
        {
            _speed.Remove(id);
            return;
        }

        var now = DateTime.UtcNow;
        long bytes = rec.DownloadedBytes;
        if (!_speed.TryGetValue(id, out var prev))
        {
            _speed[id] = (bytes, now, 0);
            return;
        }

        double seconds = (now - prev.At).TotalSeconds;
        if (seconds >= 1)
        {
            double instant = Math.Max(0, bytes - prev.Bytes) / seconds;
            double smooth = prev.Speed <= 0 ? instant : 0.6 * prev.Speed + 0.4 * instant;
            prev = (bytes, now, smooth);
            _speed[id] = prev;
        }
        if (prev.Speed <= 0) return;

        var text = $"Downloading… {Formatting.FormatByteSize((long)prev.Speed)}/s";
        if (rec.TotalBytes is > 0 && rec.TotalBytes.Value > bytes)
        {
            var left = TimeSpan.FromSeconds((rec.TotalBytes.Value - bytes) / prev.Speed);
            text += $" · {FormatLeft(left)} left";
        }
        row.Subtitle = text;
    }

    private static string FormatLeft(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min"
        : t.TotalMinutes >= 1 ? $"{(int)Math.Ceiling(t.TotalMinutes)} min"
        : $"{Math.Max(1, (int)t.TotalSeconds)} s";

    private void OnOpenClick(object sender, RoutedEventArgs e)
    {
        var rec = _manager.GetDownload((string)((FrameworkElement)sender).Tag);
        if (rec != null && File.Exists(rec.TargetPath)) OpenRequested?.Invoke(rec.TargetPath);
    }

    private void OnShowFolderClick(object sender, RoutedEventArgs e)
    {
        var rec = _manager.GetDownload((string)((FrameworkElement)sender).Tag);
        if (rec == null) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{rec.TargetPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write($"Show in folder failed: {ex.Message}"); }
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        var id = (string)((FrameworkElement)sender).Tag;
        var rec = _manager.GetDownload(id);
        if (rec == null) return;

        switch (rec.Status)
        {
            case DownloadStatus.Queued:
            case DownloadStatus.Downloading:
                _manager.PauseDownload(id);
                break;
            case DownloadStatus.Paused:
            case DownloadStatus.Failed:
                _manager.ResumeDownload(id);
                break;
        }
    }

    private void OnRemoveClick(object sender, RoutedEventArgs e) =>
        _manager.CancelDownload((string)((FrameworkElement)sender).Tag);
}
