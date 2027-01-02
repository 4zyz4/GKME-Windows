using System.ComponentModel;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using GKME.Core;
using GKME.Core.Bluetooth;
using GKME.Core.Usb.Aoa;
using GKME.Localization;
using GKMD.Internal.Usbip;

namespace GKME.Ui;

public partial class MainWindow : Window
{
    private static Window? _instance;
    private readonly MainViewModel _vm;
    private int _rebootPromptShown;
    private int _usbipInstallPromptShown;
    private int _aoaDriverPromptShown;
    private ModeHelpDialog? _modeHelpDialog;

    public static Window? Instance => _instance;

    public MainWindow() => _vm = null!;

    public MainWindow(MainViewModel vm)
    {
        DataContext = vm;
        _vm = vm;
        InitializeComponent();
        _instance = this;
        this.Closing += OnClosing;
        this.Loaded += async (_, _) => await _vm.InitializeAsync();

        // Dialogs live with the shell, not the view model; the view model only
        // raises the request.
        _vm.RebootRequired += OnRebootRequired;
        _vm.UsbipInstallRequired += OnUsbipInstallRequired;
        _vm.AoaDriverRequired += OnAoaDriverRequired;
        _vm.AlreadyRunning += OnAlreadyRunning;

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        Title = $"GKME {version}";

        UpdateLanguageChecks();
        Localizer.Instance.LanguageChanged += OnLanguageChanged;
    }

    private void OnRebootRequired()
    {
        if (Interlocked.Exchange(ref _rebootPromptShown, 1) != 0) return;
        Dispatcher.UIThread.Post(ShowRebootRequiredDialog, DispatcherPriority.Background);
    }

    private void OnUsbipInstallRequired()
    {
        if (Interlocked.Exchange(ref _usbipInstallPromptShown, 1) != 0) return;
        Dispatcher.UIThread.Post(ShowUsbipInstallDialog, DispatcherPriority.Background);
    }

    private void OnAlreadyRunning() =>
        Dispatcher.UIThread.Post(ShowAlreadyRunningDialog, DispatcherPriority.Background);

    private void OnAoaDriverRequired(AoaDriverRequiredException ex)
    {
        if (Interlocked.Exchange(ref _aoaDriverPromptShown, 1) != 0) return;
        Dispatcher.UIThread.Post(() => ShowAoaDriverDialog(ex), DispatcherPriority.Background);
    }

    private void ShowAoaDriverDialog(AoaDriverRequiredException ex)
    {
        var owner = ResolveOwner();
        if (owner == null)
        {
            Interlocked.Exchange(ref _aoaDriverPromptShown, 0);
            return;
        }

        var bg = Avalonia.Media.Color.Parse("#1E1E1E");
        var fg = Avalonia.Media.Color.Parse("#E0E0E0");
        var accent = Avalonia.Media.Color.Parse("#0E639C");
        var status = new TextBlock
        {
            Text = "",
            FontSize = 12,
            Foreground = new Avalonia.Media.SolidColorBrush(fg),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0),
            IsVisible = false,
        };
        var install = new Button
        {
            Content = Localizer.Instance.Get("Install"),
            Background = new Avalonia.Media.SolidColorBrush(accent),
            Foreground = Avalonia.Media.Brushes.White,
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(16, 6, 16, 6),
        };
        var cancel = new Button
        {
            Content = Localizer.Instance.Get("Cancel"),
            Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#3A3A3A")),
            Foreground = new Avalonia.Media.SolidColorBrush(fg),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(16, 6, 16, 6),
        };
        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancel, install },
        };
        var panel = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = Localizer.Instance.Format("Aoa_DriverMessage", ex.Product ?? "Android"),
                    FontSize = 13,
                    Foreground = new Avalonia.Media.SolidColorBrush(fg),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                },
                status,
                buttons,
            },
        };
        var dlg = new Window
        {
            Title = Localizer.Instance.Get("Aoa_DriverTitle"),
            Content = panel,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new Avalonia.Media.SolidColorBrush(bg),
        };

        dlg.Closed += (_, _) => Interlocked.Exchange(ref _aoaDriverPromptShown, 0);
        cancel.Click += (_, _) => dlg.Close();
        install.Click += async (_, _) =>
        {
            install.IsEnabled = false;
            cancel.IsEnabled = false;
            status.IsVisible = true;
            status.Text = Localizer.Instance.Get("Aoa_DriverInstalling");
            var ok = await Task.Run(() =>
                AoaDriverInstaller.Install(ex.VendorId, ex.ProductId, ex.InterfaceNumber, ex.Product));
            status.Text = Localizer.Instance.Get(ok ? "Aoa_DriverInstalled" : "Aoa_DriverFailed");
            if (!ok && !string.IsNullOrWhiteSpace(AoaDriverInstaller.LastError))
                status.Text += "\n" + AoaDriverInstaller.LastError;
            install.IsEnabled = true;
            cancel.IsEnabled = true;
            if (ok)
            {
                _vm.SetStatus("Status_Ready");
                 await Task.Delay(600);
                Interlocked.Exchange(ref _aoaDriverPromptShown, 0);
                dlg.Close();
            }
        };

        _ = dlg.ShowDialog(owner);
    }

    private void ShowUsbipInstallDialog()
    {
        Log.Info("USB/IP install dialog opening");
        var owner = ResolveOwner();

        bool applied = false;
        var dlg = new UsbipInstallDialog();
        dlg.Closed += (_, _) =>
        {
            // If nothing was installed (the user cancelled), allow the prompt
            // again on a later controller attempt.
            if (!applied) Interlocked.Exchange(ref _usbipInstallPromptShown, 0);
        };
        dlg.InstallRequested += async () =>
        {
            dlg.SetBusy();
            dlg.SetStatus(Localizer.Instance.Get("Status_UsbipExtracting"));

            UsbipInstallResult result;
            try
            {
                result = await Task.Run(() => UsbipDriverInstaller.Install(
                    s =>
                    {
                        Log.Info($"usbip install: {s}");
                        Dispatcher.UIThread.Post(() => dlg.SetStatus(s));
                    },
                    interactive: true));
            }
            catch (Exception ex)
            {
                Log.Error("USB/IP transport install failed", ex);
                dlg.SetCompleted(Localizer.Instance.Format("Status_InstallFailed", ex.Message));
                return;
            }

            Log.Info($"usbip install result: {result}");
            if (result == UsbipInstallResult.Success)
            {
                applied = true;
                // Refresh availability so controllers can be created without
                // restarting GKME.
                _vm.AfterUsbipInstalled();
                dlg.Close();
            }
            else if (result == UsbipInstallResult.RebootRequired)
            {
                applied = true;
                // Close the install dialog first, then raise a fresh reboot
                // prompt. Mark the service so every later connection is
                // refused until the machine restarts.
                dlg.Close();
                _vm.MarkRebootRequired();
                OnRebootRequired();
            }
            else
            {
                dlg.SetCompleted(Localizer.Instance.Get("Status_InstallIncomplete"));
            }
        };

        if (owner != null)
            _ = dlg.ShowDialog(owner);
        else
            dlg.Show();
    }

    private void ShowRebootRequiredDialog()
    {
        _vm.SetStatus("Status_RebootForDriver");
        var owner = ResolveOwner();

        var dlg = new RebootPromptDialog();
        dlg.Closed += (_, _) => Interlocked.Exchange(ref _rebootPromptShown, 0);
        if (owner != null)
            _ = dlg.ShowDialog(owner);
        else
            dlg.Show();
    }

    private void ShowAlreadyRunningDialog()
    {
        var lifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        var owner = ResolveOwner() ?? throw new InvalidOperationException("No main window found");

        var bgColor = Avalonia.Media.Color.Parse("#1E1E1E");
        var fgColor = Avalonia.Media.Color.Parse("#E0E0E0");
        var btnColor = Avalonia.Media.Color.Parse("#0E639C");

        var textBlock = new TextBlock
        {
            Text = Localizer.Instance.Get("Dialog_AlreadyRunning"),
            Margin = new Thickness(20),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Foreground = new Avalonia.Media.SolidColorBrush(fgColor),
            FontSize = 14
        };
        var btn = new Button
        {
            Content = Localizer.Instance.Get("Ok"),
            Margin = new Thickness(10),
            Background = new Avalonia.Media.SolidColorBrush(btnColor),
            Foreground = Avalonia.Media.Brushes.White,
            BorderThickness = new Avalonia.Thickness(0),
            CornerRadius = new Avalonia.CornerRadius(4),
            Padding = new Avalonia.Thickness(12, 6),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };
        var panel = new StackPanel
        {
            Children = { textBlock, btn }
        };
        var dlg = new Window
        {
            Content = panel,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = 320,
            Height = 160,
            CanResize = false,
            Background = new Avalonia.Media.SolidColorBrush(bgColor)
        };
        btn.Click += (_, _) =>
        {
            dlg.Close();
            lifetime?.Shutdown();
        };
        dlg.ShowDialog(owner);
    }

    private static Window? ResolveOwner()
    {
        var lifetime = Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        return Instance ?? (lifetime?.MainWindow as Window);
    }

    private void OnLanguageChanged(object? sender, System.EventArgs e)
    {
        UpdateLanguageChecks();
        _vm.RefreshLocalization();
    }

    private void UpdateLanguageChecks()
    {
        var selected = Localizer.Instance.SelectedLanguage;
        FollowSystemItem.IsChecked = selected == AppLanguage.FollowSystem;
        EnglishItem.IsChecked = selected == AppLanguage.English;
        SimplifiedChineseItem.IsChecked = selected == AppLanguage.SimplifiedChinese;
        TraditionalChineseHongKongItem.IsChecked = selected == AppLanguage.TraditionalChineseHongKong;
        TraditionalChineseTaiwanItem.IsChecked = selected == AppLanguage.TraditionalChineseTaiwan;
        RussianItem.IsChecked = selected == AppLanguage.Russian;
        FrenchItem.IsChecked = selected == AppLanguage.French;
    }

    private void OnLanguageMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string tag) return;

        switch (tag)
        {
            case nameof(AppLanguage.FollowSystem):
                Localizer.Instance.SetLanguage(AppLanguage.FollowSystem);
                break;
            case nameof(AppLanguage.English):
                Localizer.Instance.SetLanguage(AppLanguage.English);
                break;
            case nameof(AppLanguage.SimplifiedChinese):
                Localizer.Instance.SetLanguage(AppLanguage.SimplifiedChinese);
                break;
            case nameof(AppLanguage.TraditionalChineseHongKong):
                Localizer.Instance.SetLanguage(AppLanguage.TraditionalChineseHongKong);
                break;
            case nameof(AppLanguage.TraditionalChineseTaiwan):
                Localizer.Instance.SetLanguage(AppLanguage.TraditionalChineseTaiwan);
                break;
            case nameof(AppLanguage.Russian):
                Localizer.Instance.SetLanguage(AppLanguage.Russian);
                break;
            case nameof(AppLanguage.French):
                Localizer.Instance.SetLanguage(AppLanguage.French);
                break;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        e.Cancel = true;

        // Keep running in the tray on both platforms, but only when the icon
        // is really there: on Linux Avalonia accepts the registration without
        // a StatusNotifier host, and a hidden window would then be
        // unreachable. Re-check the host so a tray that disappeared after
        // startup does not swallow the window either.
        if (App.TrayAvailable && TrayHost.IsAvailable())
        {
            Hide();
            return;
        }

        _ = SafeCloseAsync();
    }

    public async Task SafeCloseAsync()
    {
        try
        {
            await _vm.ShutdownAsync();
        }
        catch { }
        try
        {
            Closing -= OnClosing;
        }
        catch { }
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime lifetime)
        {
            lifetime.Shutdown();
        }
    }

    private async void OnManualConnectClick(object? sender, RoutedEventArgs e)
    {
        await _vm.ConnectByIpAsync();
    }

    private async void OnMenuManualConnectClick(object? sender, RoutedEventArgs e)
    {
        await _vm.ConnectByIpAsync();
    }

    private async void OnMenuRefreshClick(object? sender, RoutedEventArgs e)
    {
        await _vm.RefreshAsync();
    }

    private async void OnMenuDisconnectAllClick(object? sender, RoutedEventArgs e)
    {
        await _vm.DisconnectAllAsync();
    }

    private async void OnCardConnectClick(object? sender, RoutedEventArgs e)
    {
        var card = (sender as Control)?.DataContext as DeviceCardViewModel;
        if (card != null)
            await _vm.ConnectAsync(card);
    }

    private async void OnCardDisconnectClick(object? sender, RoutedEventArgs e)
    {
        var card = (sender as Control)?.DataContext as DeviceCardViewModel;
        if (card != null)
            await _vm.DisconnectAsync(card);
    }

    private async void OnEndpointConnectClick(object? sender, RoutedEventArgs e)
    {
        var ep = (sender as Control)?.DataContext as DeviceEndpointViewModel;
        if (ep != null)
            await _vm.ConnectEndpointAsync(ep);
    }

    private async void OnEndpointDisconnectClick(object? sender, RoutedEventArgs e)
    {
        var ep = (sender as Control)?.DataContext as DeviceEndpointViewModel;
        if (ep != null)
            await _vm.DisconnectEndpointAsync(ep);
    }

    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        await _vm.RefreshAsync();
    }

    private async void OnModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || e.AddedItems[0] is not ControllerModeOption option) return;
        var card = (sender as Control)?.DataContext as DeviceCardViewModel;
        if (card == null || card.IsRestoringMode) return;
        await _vm.SetModeAsync(card, option.Mode);
    }

    private async void OnModeHelpClick(object? sender, RoutedEventArgs e)
    {
        if (_modeHelpDialog != null) return;

        var dialog = new ModeHelpDialog();
        _modeHelpDialog = dialog;
        try
        {
            await dialog.ShowDialog(this);
            // The modal restores focus to the "?" button when it closes.
            // If Enter/Space auto-repeat is still active, that would
            // immediately reopen the dialog; park focus on a neutral root.
            RootLayout.Focus();
        }
        finally
        {
            _modeHelpDialog = null;
        }
    }

    private async void OnAboutClick(object? sender, RoutedEventArgs e)
    {
        var dialog = new AboutDialog();
        await dialog.ShowDialog(this);
    }

    private void OnShowLogClick(object? sender, RoutedEventArgs e)
    {
        LogWindow.ShowWindow();
    }

    /// <summary>Flips the transport between HTTP and the built-in self-signed
    /// HTTPS. Uses Click rather than IsCheckedChanged so the initial binding and
    /// the revert after a failed restart never trigger another restart.</summary>
    private void OnWebHttpsToggleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox box) return;

        var settings = new SettingsStore().Load();
        settings.WebHttps.Enabled = box.IsChecked == true;
        new SettingsStore().Save(settings);

        // On failure the view model re-reads the actual state, so the binding
        // puts the checkbox back where it was.
        (Application.Current as App)?.RestartWebServer();
    }
}
