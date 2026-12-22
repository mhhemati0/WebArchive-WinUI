using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using WebArchive.Services;

namespace WebArchive.Views;

public sealed partial class WelcomeDialog : ContentDialog
{
    public WelcomeDialog()
    {
        InitializeComponent();
        try
        {
            AppIcon.Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png")));
        }
        catch (Exception) { }
    }

    // Closing with Esc leaves the welcome screen enabled; only "Get Started" dismisses it for good.
    private void OnGetStarted(ContentDialog sender, ContentDialogButtonClickEventArgs args) =>
        AppState.Instance.ShowWelcome = false;
}
