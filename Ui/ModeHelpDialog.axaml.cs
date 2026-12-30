using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using GKME.Core;
using GKME.Localization;

namespace GKME.Ui;

/// <summary>Help dialog opened from the "?" button next to the emulated
/// controller type selector. Lists the capabilities, compatibility, and best
/// use cases for every available controller mode.</summary>
public partial class ModeHelpDialog : Window
{
    private static readonly IBrush CardBackground = new SolidColorBrush(Color.Parse("#2D2D2D"));
    private static readonly IBrush CardBorder = new SolidColorBrush(Color.Parse("#3E3E3E"));
    private static readonly IBrush PrimaryText = new SolidColorBrush(Color.Parse("#E0E0E0"));
    private static readonly IBrush LabelText = new SolidColorBrush(Color.Parse("#79B8E8"));

    private sealed record ModeHelpEntry(
        ControllerMode Mode,
        string CapabilitiesKey,
        string CompatibilityKey,
        string ScenariosKey);

    private static readonly ModeHelpEntry[] Entries =
    {
        new(ControllerMode.Ds4,
            "ModeHelp_Ds4_Capabilities", "ModeHelp_Ds4_Compatibility", "ModeHelp_Ds4_Scenarios"),
        new(ControllerMode.Dualsense,
            "ModeHelp_Dualsense_Capabilities", "ModeHelp_Dualsense_Compatibility", "ModeHelp_Dualsense_Scenarios"),
        new(ControllerMode.Xbox360,
            "ModeHelp_Xbox360_Capabilities", "ModeHelp_Xbox360_Compatibility", "ModeHelp_Xbox360_Scenarios"),
        new(ControllerMode.XboxOne,
            "ModeHelp_XboxOne_Capabilities", "ModeHelp_XboxOne_Compatibility", "ModeHelp_XboxOne_Scenarios"),
        new(ControllerMode.XboxSeries,
            "ModeHelp_XboxSeries_Capabilities", "ModeHelp_XboxSeries_Compatibility", "ModeHelp_XboxSeries_Scenarios"),
        new(ControllerMode.SwitchPro,
            "ModeHelp_SwitchPro_Capabilities", "ModeHelp_SwitchPro_Compatibility", "ModeHelp_SwitchPro_Scenarios"),
        new(ControllerMode.JoyCon,
            "ModeHelp_JoyCon_Capabilities", "ModeHelp_JoyCon_Compatibility", "ModeHelp_JoyCon_Scenarios"),
    };

    public ModeHelpDialog()
    {
        InitializeComponent();
        BuildContent();

        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        Closed += OnClosed;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => BuildContent();

    private void OnClosed(object? sender, EventArgs e) =>
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void BuildContent()
    {
        ModesPanel.Children.Clear();

        foreach (var entry in Entries)
        {
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(new TextBlock
            {
                Text = DeviceCardViewModel.DisplayName(entry.Mode),
                FontSize = 14,
                FontWeight = FontWeight.SemiBold,
                Foreground = PrimaryText,
            });
            stack.Children.Add(CreateRow(
                Localizer.Instance.Get("ModeHelp_Capabilities"),
                Localizer.Instance.Get(entry.CapabilitiesKey)));
            stack.Children.Add(CreateRow(
                Localizer.Instance.Get("ModeHelp_Compatibility"),
                Localizer.Instance.Get(entry.CompatibilityKey)));
            stack.Children.Add(CreateRow(
                Localizer.Instance.Get("ModeHelp_Scenarios"),
                Localizer.Instance.Get(entry.ScenariosKey)));

            ModesPanel.Children.Add(new Border
            {
                Background = CardBackground,
                BorderBrush = CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14),
                Child = stack,
            });
        }
    }

    private static Control CreateRow(string label, string text)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("100,*") };

        var labelBlock = new TextBlock
        {
            Text = label,
            FontSize = 12,
            FontWeight = FontWeight.SemiBold,
            Foreground = LabelText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 8, 0),
        };
        var textBlock = new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = PrimaryText,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
        };

        Grid.SetColumn(labelBlock, 0);
        Grid.SetColumn(textBlock, 1);
        grid.Children.Add(labelBlock);
        grid.Children.Add(textBlock);
        return grid;
    }
}
