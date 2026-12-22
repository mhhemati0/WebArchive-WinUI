using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WebArchive.Services;

namespace WebArchive;

public partial class App : Application
{
    public static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppState.Instance.Load();
        Notifier.Init();

        var downloads = DownloadManager.Instance;
        downloads.Initialize(DispatcherQueue.GetForCurrentThread());
        downloads.Load();
        downloads.AutoResumeAll();

        _ = WebViewHost.GetEnvironmentAsync();   // start the WebView2 runtime early; first archive opens faster

        MainWindow = new MainWindow();
        MainWindow.Activate();
    }
}
