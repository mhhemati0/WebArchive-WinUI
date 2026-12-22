using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WebArchive.Services;

using System.Collections.ObjectModel;

namespace WebArchive.Views;

public sealed class StorageRow
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string SizeText { get; set; } = "";
}

/// <summary>App settings. Changes are saved at once; the window is told which one changed.</summary>
public sealed partial class SettingsPage : UserControl
{
    private bool _loading = true;

    /// <summary>"theme", "dark", "zoom", "folder", "history", ...</summary>
    public event Action<string>? SettingChanged;

    public SettingsPage()
    {
        InitializeComponent();
        var state = AppState.Instance;
        ThemeBox.SelectedIndex = state.Theme switch { "light" => 1, "dark" => 2, _ => 0 };
        DarkArticlesSwitch.IsOn = state.DarkArticles;
        ZoomSlider.Value = Math.Round(state.DefaultZoom * 100);
        ZoomText.Text = $"{(int)ZoomSlider.Value}%";
        RestoreSwitch.IsOn = state.RestoreTabs;
        NotifySwitch.IsOn = state.NotifyDownloads;
        WelcomeSwitch.IsOn = state.ShowWelcome;
        UpdateFolderText();
        _loading = false;
        Loaded += (_, _) => LoadStorage();
    }

    public ObservableCollection<StorageRow> StorageRows { get; } = new();

    private void OnStorageExpanding(Expander sender, ExpanderExpandingEventArgs args) => LoadStorage();

    private void LoadStorage()
    {
        StorageRows.Clear();
        long total = 0;
        var folder = AppState.Instance.LibraryFolder;
        try
        {
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.zim")
                             .Select(f => new FileInfo(f)).OrderByDescending(f => f.Length))
                {
                    total += file.Length;
                    StorageRows.Add(new StorageRow
                    {
                        Name = System.IO.Path.GetFileNameWithoutExtension(file.Name),
                        Path = file.FullName,
                        SizeText = Formatting.FormatByteSize(file.Length),
                    });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        StorageSummary.Text = StorageRows.Count == 0
            ? "Nothing downloaded yet"
            : $"{StorageRows.Count} archive{(StorageRows.Count == 1 ? "" : "s")} · {Formatting.FormatByteSize(total)}";
        StorageEmpty.Visibility = StorageRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        StorageList.Visibility = StorageRows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnStorageDeleteClick(object sender, RoutedEventArgs e)
    {
        var path = (string)((FrameworkElement)sender).Tag;
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        var dialog = new ContentDialog
        {
            Title = "Delete this archive?",
            Content = $"\"{name}\" will be moved to the Recycle Bin. You would need to download it again to read it offline.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await DialogService.ShowAsync(dialog) != ContentDialogResult.Primary) return;

        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            await file.DeleteAsync(Windows.Storage.StorageDeleteOption.Default);
        }
        catch (Exception ex)
        {
            await DialogService.ShowAsync(new ContentDialog
            {
                Title = "Could not delete it",
                Content = "Close any tab that has this archive open and try again.\n\n" + ex.Message,
                CloseButtonText = "OK",
            });
            return;
        }
        LoadStorage();
        SettingChanged?.Invoke("folder");      // the library page rescans the next time it is shown
    }


    private void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e) =>
        ContentPanel.Width = Math.Max(0, Math.Min(680, e.NewSize.Width - 32));

    private void UpdateFolderText()
    {
        var folder = AppState.Instance.LibraryFolder;
        FolderText.Text = string.IsNullOrEmpty(folder) ? "Not chosen yet" : folder;
        ToolTipService.SetToolTip(FolderText, FolderText.Text);
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        AppState.Instance.Theme = ThemeBox.SelectedIndex switch { 1 => "light", 2 => "dark", _ => "system" };
        SettingChanged?.Invoke("theme");
    }

    private void OnDarkArticlesToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        AppState.Instance.DarkArticles = DarkArticlesSwitch.IsOn;
        SettingChanged?.Invoke("dark");
    }

    private void OnZoomChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (ZoomText == null) return;           // raised while the XAML is still being created
        ZoomText.Text = $"{(int)e.NewValue}%";
        if (_loading) return;
        AppState.Instance.DefaultZoom = e.NewValue / 100.0;
        SettingChanged?.Invoke("zoom");
    }

    private async void OnChangeFolderClick(object sender, RoutedEventArgs e)
    {
        var path = await Pickers.PickFolderAsync();
        if (string.IsNullOrEmpty(path)) return;
        AppState.Instance.LibraryFolder = path;
        UpdateFolderText();
        SettingChanged?.Invoke("folder");
    }

    private void OnRestoreToggled(object sender, RoutedEventArgs e)
    {
        if (!_loading) AppState.Instance.RestoreTabs = RestoreSwitch.IsOn;
    }

    private void OnNotifyToggled(object sender, RoutedEventArgs e)
    {
        if (!_loading) AppState.Instance.NotifyDownloads = NotifySwitch.IsOn;
    }

    private void OnWelcomeToggled(object sender, RoutedEventArgs e)
    {
        if (!_loading) AppState.Instance.ShowWelcome = WelcomeSwitch.IsOn;
    }

    private async void OnClearHistoryClick(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Clear history?",
            Content = "The list of pages you visited in every archive will be removed. Bookmarks are not affected.",
            PrimaryButtonText = "Clear",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await DialogService.ShowAsync(dialog) == ContentDialogResult.Primary)
        {
            AppState.Instance.ClearAllHistory();
            SettingChanged?.Invoke("history");
        }
    }
}
