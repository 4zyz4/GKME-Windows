using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using GKME.Localization;

namespace GKME.Ui;

/// <summary>Small message box used by the About page when a manual update
/// check finds nothing or fails.</summary>
internal static class MessageWindow
{
    private static readonly IBrush PrimaryText = new SolidColorBrush(Color.Parse("#E0E0E0"));

    public static async Task ShowAsync(Window owner, string title, string message)
    {
        var closeButton = new Button
        {
            Content = Localizer.Instance.Get("Close"),
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(16, 6, 16, 6),
            Background = new SolidColorBrush(Color.Parse("#3A3A3A")),
            Foreground = PrimaryText,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
        };

        var dialog = new Window
        {
            Title = title,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#1E1E1E")),
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 16,
                Children =
                {
                    new TextBlock
                    {
                        Text = message,
                        FontSize = 13,
                        Foreground = PrimaryText,
                        TextWrapping = TextWrapping.Wrap,
                    },
                    closeButton,
                },
            },
        };

        closeButton.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
    }
}
