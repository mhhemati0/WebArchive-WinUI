using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using WebArchive.Services;

namespace WebArchive.Views;

/// <summary>Builds the "Details" dialog for a ZIM file (a plain ContentDialog, no subclass).</summary>
internal static class ZimDetailsDialog
{
    public static ContentDialog Create(ZimDetails d)
    {
        var grid = new Grid { ColumnSpacing = 20, RowSpacing = 10, Width = 460 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var dim = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        int row = 0;

        void Add(string caption, UIElement value)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock
            {
                Text = caption, Foreground = dim,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetRow(label, row);
            Grid.SetRow((FrameworkElement)value, row);
            Grid.SetColumn((FrameworkElement)value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
            row++;
        }

        TextBlock Text(string s) => new()
        {
            Text = s, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var icon = ImageHelper.FromBytes(d.Icon);
        UIElement iconElement = icon != null
            ? new Image { Source = icon, Width = 48, Height = 48, HorizontalAlignment = HorizontalAlignment.Left }
            : new FontIcon { Glyph = "\uE8F1", FontSize = 40, HorizontalAlignment = HorizontalAlignment.Left };
        Add("Favicon", iconElement);

        Add("Title", Text(d.Title));

        var location = new HyperlinkButton
        {
            Content = new TextBlock { Text = d.Location, TextWrapping = TextWrapping.Wrap },
            Padding = new Thickness(0),
        };
        location.Click += async (_, _) =>
        {
            try { await Windows.System.Launcher.LaunchFolderPathAsync(d.Location); } catch (Exception) { }
        };
        Add("Location", location);

        Add("Date", Text(d.Date));
        Add("Lang", Text(d.Lang));
        Add("Size", Text(d.Size));
        Add("Name", Text(d.Name));
        Add("Id", Text(d.Id));
        Add("Description", Text(d.Description));
        Add("Article count", Text(d.ArticleCount));
        Add("Media count", Text(d.MediaCount));
        Add("Creator", Text(d.Creator));
        Add("Publisher", Text(d.Publisher));
        Add("Tags", Text(d.Tags));

        return new ContentDialog
        {
            Title = "Details",
            Content = new ScrollViewer { Content = grid, MaxHeight = 520, Padding = new Thickness(0, 0, 12, 0) },
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };
    }
}
