using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using GKME.Core;
using GKME.Localization;

namespace GKME.Ui;

public partial class AboutDialog : Window
{
    private const string GkmeSourceUrl = "https://github.com/4zyz4/gkme";

    private static readonly IBrush PrimaryText = new SolidColorBrush(Color.Parse("#E0E0E0"));
    private static readonly IBrush SecondaryText = new SolidColorBrush(Color.Parse("#9D9D9D"));
    private static readonly IBrush DividerBrush = new SolidColorBrush(Color.Parse("#3E3E3E"));

    private bool _checkingUpdate;

    /// <summary>关于页展示的一条开源项目。项目名保持英文原名，
    /// 用途来自本地化键，点击后打开对应网址。</summary>
    private sealed record AboutProject(string Name, string DescriptionKey, string Url);

    /// <summary>README「鸣谢 → 随包分发的第三方资源」中的一条不可点击资源。</summary>
    private sealed record BundledResource(string NameKey, string License, string DescriptionKey);

    /// <summary>README「鸣谢 → 参考与衍生项目」。</summary>
    private static readonly AboutProject[] ReferencedProjects =
    {
        new("HIDMaestro", "About_ProjectHidMaestroDesc", "https://github.com/hifihedgehog/HIDMaestro"),
        new("usbip-win2", "About_ProjectUsbipDesc", "https://github.com/vadimgrn/usbip-win2"),
        new("Moonlight", "About_ProjectMoonlightDesc", "https://github.com/moonlight-stream/moonlight-android"),
        new("Axixi2233/moonlight-android", "About_ProjectAxixiDesc", "https://github.com/Axixi2233/moonlight-android"),
        new("qiin2333/moonlight-vplus", "About_ProjectVPlusDesc", "https://github.com/qiin2333/moonlight-vplus"),
        new("NEXPAD", "About_ProjectNexpadDesc", "https://github.com/parmarsanket/NEXPAD"),
    };

    /// <summary>README「鸣谢 → 使用的开源库」。</summary>
    private static readonly AboutProject[] OpenSourceLibraries =
    {
        new("Avalonia", "About_ProjectAvaloniaDesc", "https://avaloniaui.net/"),
        new("Google.Protobuf", "About_ProjectProtobufDesc", "https://github.com/protocolbuffers/protobuf"),
        new("Tmds.DBus.Protocol", "About_ProjectTmdsDbusDesc", "https://github.com/tmds/Tmds.DBus"),
        new("GKMD", "About_ProjectGkmdDesc", "https://github.com/4zyz4/GKMD"),
        new("SDL3 / HIDAPI", "About_ProjectSdl3Desc", "https://libsdl.org/"),
        new("libusb", "About_ProjectLibusbDesc", "https://github.com/libusb/libusb"),
        new("libwdi", "About_ProjectLibwdiDesc", "https://github.com/pbatard/libwdi"),
    };

    /// <summary>README「鸣谢 → 随包分发的第三方资源」。</summary>
    private static readonly BundledResource[] BundledResources =
    {
        new("About_ResourceWqyName", "Apache-2.0", "About_ResourceWqyDesc"),
        new("About_ResourceAppImageName", "MIT", "About_ResourceAppImageDesc"),
        new("About_ResourceAdbName", "Apache-2.0", "About_ResourceAdbDesc"),
        new("About_ResourceUsbipName", "BSD-2-Clause", "About_ResourceUsbipDesc"),
        new("About_ResourceLibusbName", "LGPL-2.1-or-later", "About_ResourceLibusbDesc"),
        new("About_ResourceLibwdiName", "LGPL-3.0-or-later", "About_ResourceLibwdiDesc"),
    };

    public AboutDialog()
    {
        InitializeComponent();
        BuildProjectLists();
        UpdateDynamicText();

        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        Closed += OnClosed;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateDynamicText();
        BuildProjectLists();
        if (_checkingUpdate)
            CheckUpdateButton.Content = Localizer.Instance.Get("Update_Checking");
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Localizer.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void UpdateDynamicText()
    {
        var version = typeof(AboutDialog).Assembly.GetName().Version?.ToString()
            ?? Localizer.Instance.Get("UnknownVersion");
        VersionTextBlock.Text = Localizer.Instance.Format("Version", version);
    }

    /// <summary>用代码生成开源项目行，避免在 XAML 里重复八份相同结构。</summary>
    private void BuildProjectLists()
    {
        ReferencedProjectsPanel.Children.Clear();
        OpenSourceLibrariesPanel.Children.Clear();
        BundledResourcesPanel.Children.Clear();
        AddProjectRows(ReferencedProjectsPanel, ReferencedProjects);
        AddProjectRows(OpenSourceLibrariesPanel, OpenSourceLibraries);
        AddResourceRows(BundledResourcesPanel, BundledResources);
    }

    private void AddProjectRows(StackPanel panel, IReadOnlyList<AboutProject> projects)
    {
        for (var i = 0; i < projects.Count; i++)
        {
            if (i > 0) AddDivider(panel);
            panel.Children.Add(CreateProjectRow(projects[i]));
        }
    }

    private void AddResourceRows(StackPanel panel, IReadOnlyList<BundledResource> resources)
    {
        for (var i = 0; i < resources.Count; i++)
        {
            if (i > 0) AddDivider(panel);
            panel.Children.Add(CreateResourceRow(resources[i]));
        }
    }

    private static void AddDivider(StackPanel panel)
    {
        panel.Children.Add(new Border
        {
            Height = 1,
            Background = DividerBrush,
            Margin = new Thickness(12, 0, 12, 0),
        });
    }

    private Control CreateProjectRow(AboutProject project)
    {
        var name = new TextBlock
        {
            Text = project.Name,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = PrimaryText,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var arrow = new TextBlock
        {
            Text = "↗",
            FontSize = 13,
            Foreground = SecondaryText,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        titleRow.Children.Add(name);
        Grid.SetColumn(arrow, 1);
        titleRow.Children.Add(arrow);

        var description = new TextBlock
        {
            Text = Localizer.Instance.Get(project.DescriptionKey),
            FontSize = 12,
            Foreground = SecondaryText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        };

        var row = new Button
        {
            Classes = { "project" },
            Content = new StackPanel { Children = { titleRow, description } },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        row.Click += (_, _) => OpenExternalUrl(project.Url);
        return row;
    }

    private Control CreateResourceRow(BundledResource resource)
    {
        var name = new TextBlock
        {
            Text = Localizer.Instance.Get(resource.NameKey),
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = PrimaryText,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var license = new TextBlock
        {
            Text = resource.License,
            FontSize = 11,
            Foreground = SecondaryText,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };

        var titleRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        titleRow.Children.Add(name);
        Grid.SetColumn(license, 1);
        titleRow.Children.Add(license);

        var description = new TextBlock
        {
            Text = Localizer.Instance.Get(resource.DescriptionKey),
            FontSize = 12,
            Foreground = SecondaryText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        };

        return new Border
        {
            Padding = new Thickness(12, 10),
            Child = new StackPanel { Children = { titleRow, description } },
        };
    }

    private void OnSourceClick(object? sender, RoutedEventArgs e) => OpenExternalUrl(GkmeSourceUrl);

    private void OnWebsiteClick(object? sender, RoutedEventArgs e) =>
        OpenExternalUrl(UpdateChecker.OfficialWebsiteUrl);

    private void OnLicenseClick(object? sender, RoutedEventArgs e)
    {
        _ = new LicenseDialog().ShowDialog(this);
    }

    private void OnSponsorClick(object? sender, RoutedEventArgs e)
    {
        _ = new SponsorDialog().ShowDialog(this);
    }

    /// <summary>Manual check from the About page: it ignores the three-day
    /// throttle and always reports a result, including "up to date" and
    /// network failures.</summary>
    private async void OnCheckUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_checkingUpdate) return;

        _checkingUpdate = true;
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = Localizer.Instance.Get("Update_Checking");
        try
        {
            var result = await UpdateChecker.CheckAsync(UpdateFlow.CurrentVersion);
            switch (result.Status)
            {
                case UpdateCheckStatus.Available when result.Version != null:
                    await UpdateFlow.PresentAvailableAsync(this, result.Version);
                    break;
                case UpdateCheckStatus.UpToDate:
                    await MessageWindow.ShowAsync(
                        this,
                        Localizer.Instance.Get("About_CheckUpdate"),
                        Localizer.Instance.Get("Update_UpToDate"));
                    break;
                default:
                    await MessageWindow.ShowAsync(
                        this,
                        Localizer.Instance.Get("About_CheckUpdate"),
                        Localizer.Instance.Get("Update_CheckFailed"));
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("about: update check failed", ex);
        }
        finally
        {
            _checkingUpdate = false;
            CheckUpdateButton.Content = Localizer.Instance.Get("About_CheckUpdate");
            CheckUpdateButton.IsEnabled = true;
        }
    }

    /// <summary>打开外部链接；没有可用浏览器时给出提示，而不是崩溃。</summary>
    private void OpenExternalUrl(string url)
    {
        if (ExternalLink.TryOpen(url)) return;
        _ = MessageWindow.ShowAsync(
            this,
            Localizer.Instance.Get("About_Title"),
            Localizer.Instance.Get("About_UnableToOpenLink"));
    }
}
