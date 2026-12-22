using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using WebArchive.Services;

namespace WebArchive.ViewModels;

/// <summary>A ZIM file in the home page library.</summary>
public sealed class LibraryItem
{
    // Plain get/set properties: the XAML compiler cannot bind to required/init members.
    public string Path { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string SizeText { get; set; } = "";
    public ImageSource? Icon { get; set; }
    public Visibility IconVisibility => Icon != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => Icon == null ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>A history / bookmark row.</summary>
public sealed class PageRow
{
    public PageRow() { }
    public PageRow(string uri, string title) { Uri = uri; Title = title; }
    public string Uri { get; set; } = "";
    public string Title { get; set; } = "";
}

/// <summary>A row in the Downloads dialog.</summary>
public sealed class DownloadRowViewModel : ObservableObject
{
    private string _title = "", _subtitle = "", _progressText = "", _actionGlyph = "\uE769", _actionTooltip = "";
    private double _progress;
    private bool _actionEnabled = true;
    private Visibility _progressVisibility = Visibility.Collapsed;
    private Visibility _finishedVisibility = Visibility.Collapsed;

    public DownloadRowViewModel(string id) { Id = id; }

    public string Id { get; }
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    /// <summary>0-100</summary>
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public Visibility ProgressVisibility { get => _progressVisibility; set => Set(ref _progressVisibility, value); }
    public string ActionGlyph { get => _actionGlyph; set => Set(ref _actionGlyph, value); }
    public string ActionTooltip { get => _actionTooltip; set => Set(ref _actionTooltip, value); }
    public bool ActionEnabled { get => _actionEnabled; set => Set(ref _actionEnabled, value); }
    public Visibility FinishedVisibility { get => _finishedVisibility; set => Set(ref _finishedVisibility, value); }

    public void Refresh(DownloadRecord rec)
    {
        long downloaded = rec.DownloadedBytes;
        long? total = rec.TotalBytes;
        double fraction = total is > 0 ? Math.Min((double)downloaded / total.Value, 1.0) : 0.0;
        string sizeBit = total is > 0
            ? $"{Formatting.FormatByteSize(downloaded)} of {Formatting.FormatByteSize(total)}"
            : Formatting.FormatByteSize(downloaded);

        Title = string.IsNullOrEmpty(rec.Title) ? rec.TargetPath : rec.Title;
        FinishedVisibility = rec.Status == DownloadStatus.Completed ? Visibility.Visible : Visibility.Collapsed;

        switch (rec.Status)
        {
            case DownloadStatus.Queued:
            case DownloadStatus.Downloading:
                Subtitle = rec.Status == DownloadStatus.Downloading ? "Downloading…" : "Waiting…";
                ProgressVisibility = Visibility.Visible;
                Progress = fraction * 100;
                ProgressText = total is > 0 ? $"{(int)(fraction * 100)}%" : sizeBit;
                ActionGlyph = "\uE769";   // pause
                ActionTooltip = "Pause";
                ActionEnabled = true;
                break;
            case DownloadStatus.Paused:
                Subtitle = $"Paused — {sizeBit}";
                ProgressVisibility = Visibility.Visible;
                Progress = fraction * 100;
                ProgressText = total is > 0 ? $"{(int)(fraction * 100)}%" : sizeBit;
                ActionGlyph = "\uE768";   // play
                ActionTooltip = "Resume";
                ActionEnabled = true;
                break;
            case DownloadStatus.Completed:
                Subtitle = $"Downloaded — {Formatting.FormatByteSize(total ?? downloaded)}";
                ProgressVisibility = Visibility.Collapsed;
                ActionGlyph = "\uE73E";   // check
                ActionTooltip = $"Saved to {rec.TargetPath}";
                ActionEnabled = false;
                break;
            case DownloadStatus.Failed:
                Subtitle = $"Failed — {(string.IsNullOrEmpty(rec.Error) ? "Unknown error" : rec.Error)}";
                ProgressVisibility = Visibility.Collapsed;
                ActionGlyph = "\uE72C";   // refresh
                ActionTooltip = "Retry";
                ActionEnabled = true;
                break;
        }
    }
}

/// <summary>A result card in the Kiwix library dialog, including its download button.</summary>
public sealed class KiwixCardViewModel : ObservableObject
{
    private ImageSource? _icon;
    private Visibility _progressVisibility = Visibility.Collapsed;
    private double _progress;
    private string _progressText = "";
    private bool _indeterminate;
    private string _glyph = "\uE896", _tooltip = "Download ZIM file…";
    private bool _buttonEnabled = true;

    public KiwixCardViewModel(KiwixEntry entry)
    {
        Entry = entry;
        DownloadUrl = entry.DownloadUrl;
        if (DownloadUrl != null)
            ZimId = entry.ZimId ?? KiwixClient.FallbackId(DownloadUrl);
    }

    public KiwixEntry Entry { get; }
    public string? DownloadUrl { get; }
    public string? ZimId { get; }
    public string? DownloadId { get; set; }

    public string Title => Entry.Title;
    public string Summary => Entry.Summary;
    public string MetaText => string.Join(" • ", new[] { Entry.Category, Entry.Language }.Where(s => !string.IsNullOrEmpty(s)));
    public Visibility MetaVisibility => MetaText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string SizeText => Formatting.FormatByteSize(Entry.SizeBytes);
    public Visibility DownloadVisibility => DownloadUrl != null ? Visibility.Visible : Visibility.Collapsed;

    public ImageSource? Icon { get => _icon; set { if (Set(ref _icon, value)) { OnIcon(); } } }
    public Visibility IconVisibility => _icon != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FallbackIconVisibility => _icon == null ? Visibility.Visible : Visibility.Collapsed;
    private void OnIcon()
    {
        Raise(nameof(IconVisibility));
        Raise(nameof(FallbackIconVisibility));
    }

    public Visibility ProgressVisibility { get => _progressVisibility; set => Set(ref _progressVisibility, value); }
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public string ProgressText { get => _progressText; set => Set(ref _progressText, value); }
    public bool Indeterminate { get => _indeterminate; set => Set(ref _indeterminate, value); }
    public string ButtonGlyph { get => _glyph; set => Set(ref _glyph, value); }
    public string ButtonTooltip { get => _tooltip; set => Set(ref _tooltip, value); }
    public bool ButtonEnabled { get => _buttonEnabled; set => Set(ref _buttonEnabled, value); }

    private void Raise(string name) => RaiseChanged(name);

    /// <summary>Re-computes the button / progress state from the download manager.</summary>
    public void Refresh()
    {
        if (DownloadUrl == null) return;
        var manager = DownloadManager.Instance;
        var rec = manager.GetDownload(DownloadId);

        if (rec == null)
        {
            var done = manager.CompletedPathFor(ZimId);
            ProgressVisibility = Visibility.Collapsed;
            if (done != null)
            {
                ButtonGlyph = "\uE73E";
                ButtonEnabled = false;
                ButtonTooltip = $"Already in your library ({done})";
            }
            else
            {
                ButtonGlyph = "\uE896";
                ButtonEnabled = true;
                ButtonTooltip = "Download ZIM file…";
            }
            return;
        }

        long downloaded = rec.DownloadedBytes;
        long? total = rec.TotalBytes;
        double fraction = total is > 0 ? Math.Min((double)downloaded / total.Value, 1.0) : 0.0;

        switch (rec.Status)
        {
            case DownloadStatus.Queued:
            case DownloadStatus.Downloading:
                ProgressVisibility = Visibility.Visible;
                Indeterminate = total is not > 0;
                Progress = fraction * 100;
                ProgressText = total is > 0
                    ? $"{(int)(fraction * 100)}%"
                    : downloaded == 0 ? "Connecting…" : Formatting.FormatByteSize(downloaded);
                ButtonGlyph = "\uE769";
                ButtonEnabled = true;
                ButtonTooltip = "Pause download";
                break;
            case DownloadStatus.Paused:
                ProgressVisibility = Visibility.Visible;
                Indeterminate = false;
                Progress = fraction * 100;
                ProgressText = "Paused";
                ButtonGlyph = "\uE768";
                ButtonEnabled = true;
                ButtonTooltip = "Resume download";
                break;
            case DownloadStatus.Completed:
                ProgressVisibility = Visibility.Collapsed;
                ButtonGlyph = "\uE73E";
                ButtonEnabled = false;
                ButtonTooltip = $"Saved to {rec.TargetPath}";
                break;
            case DownloadStatus.Failed:
                ProgressVisibility = Visibility.Visible;
                Indeterminate = false;
                Progress = 0;
                ProgressText = "Failed — click to retry";
                ButtonGlyph = "\uE72C";
                ButtonEnabled = true;
                ButtonTooltip = $"Download failed: {rec.Error}";
                break;
        }
    }
}
