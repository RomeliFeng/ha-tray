using System.Reflection;
using System.Runtime.InteropServices;
using HaTray.Ha;
using HaTray.Model;
using HaTray.Ui;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;
using static HaTray.Native.Win32;

namespace HaTray;

internal enum SettingsTab
{
    General,
    Connection,
    Notifications,
    About,
}

/// <summary>
/// 统一设置窗口：左侧导航（通用 / 连接 / 通知 / 关于），右侧分组行排版。
/// 通用与通知开关即时生效；连接页（地址、令牌）经「测试并保存」校验后生效。
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private const string RepoUrl = "https://github.com/RomeliFeng/ha-tray";
    private static readonly string[] Languages = ["auto", "zh", "en"];

    private readonly Settings _settings;
    private readonly Home _home;
    private readonly Func<IHomeBackend?> _backend;
    private readonly Func<ReminderService?> _service;
    private readonly nint _hwnd;
    private SettingsTab _tab = SettingsTab.General;

    public SettingsWindow(Settings settings, Home home, Func<IHomeBackend?> backend, Func<ReminderService?> service, SettingsTab initialTab = SettingsTab.General)
    {
        InitializeComponent();
        _settings = settings;
        _home = home;
        _backend = backend;
        _service = service;
        _hwnd = WindowNative.GetWindowHandle(this);

        SystemBackdrop = new MicaBackdrop();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        Title = L.T("HA Tray 设置", "HA Tray Settings");
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "HaTray.ico"));
        TitleBarIcon.Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "HaTray.png")));

        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.IsMaximizable = true;
            p.IsMinimizable = true;
            p.IsResizable = true;
        }

        ApplyTitleBarTheme();
        Root.ActualThemeChanged += (_, _) =>
        {
            ApplyTitleBarTheme();
            RenderNav();
            RenderCurrentTab();
        };
        Palette.AccentChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            RenderNav();
            if (_tab != SettingsTab.Connection)
            {
                RenderCurrentTab();
            }
        });
        Root.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                if (_tab == SettingsTab.Notifications && _notifPage != NotifPage.List)
                {
                    ShowNotifList();
                    e.Handled = true;
                }
                else
                {
                    Close();
                    e.Handled = true;
                }
            }
        };

        SubscribeNotifications();
        Closed += (_, _) => UnsubscribeNotifications();

        // 居中放在鼠标所在屏幕
        GetCursorPos(out var pt);
        var monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        GetDpiForMonitor(monitor, 0, out var dpi, out _);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        var scale = dpi / 96.0;
        var work = info.rcWork;
        var w = Math.Min((int)Math.Round(760 * scale), work.Right - work.Left - (int)Math.Round(40 * scale));
        var h = Math.Min((int)Math.Round(580 * scale), work.Bottom - work.Top - (int)Math.Round(40 * scale));
        AppWindow.MoveAndResize(new RectInt32(
            work.Left + ((work.Right - work.Left - w) / 2),
            work.Top + ((work.Bottom - work.Top - h) / 2),
            w,
            h));

        SelectTab(initialTab);
    }

    /// <summary>设置项变更。参数为 true 表示需要重连（地址、令牌或语言变更）。</summary>
    public event Action<bool>? SettingsChanged;

    /// <summary>版本号只来自 csproj 的 Version（去掉编译器加的 +commit 尾巴）。</summary>
    public static string Version { get; } =
        (typeof(SettingsWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "").Split('+')[0];

    public void SelectTab(SettingsTab tab)
    {
        _tab = tab;
        _notifPage = NotifPage.List;
        _notifEntity = null;
        RenderNav();
        RenderCurrentTab();
    }

    private void ApplyTitleBarTheme()
    {
        var dark = Root.ActualTheme != ElementTheme.Light;
        var value = dark ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref value, sizeof(int));

        var tb = AppWindow.TitleBar;
        tb.PreferredTheme = dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;
    }

    private void RenderNav()
    {
        Title = L.T("HA Tray 设置", "HA Tray Settings");
        NavTitle.Text = L.T("设置", "Settings");

        var p = Palette.For(Root.ActualTheme);
        var style = (Style)Application.Current.Resources["MacButtonStyle"];
        NavList.Children.Clear();

        (SettingsTab Tab, string Icon, string Label)[] items =
        [
            (SettingsTab.General, "cog-outline", L.T("通用", "General")),
            (SettingsTab.Connection, "link-variant", L.T("连接", "Connection")),
            (SettingsTab.Notifications, "bell-outline", L.T("通知", "Notifications")),
            (SettingsTab.About, "information-outline", L.T("关于", "About")),
        ];

        foreach (var (tab, icon, label) in items)
        {
            var selected = tab == _tab;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            if (selected)
            {
                var pill = new Border
                {
                    Width = 3,
                    Height = 16,
                    CornerRadius = new CornerRadius(1.5),
                    Background = p.Accent,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                grid.Children.Add(pill);
            }

            var glyph = Mdi.Icon(icon, 16, selected ? p.Text1 : p.Text2);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(glyph, 1);
            grid.Children.Add(glyph);

            var text = new TextBlock
            {
                Text = label,
                FontSize = 14,
                FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = selected ? p.Text1 : p.Text2,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            Grid.SetColumn(text, 2);
            grid.Children.Add(text);

            var button = new Button
            {
                Style = style,
                Height = 36,
                Padding = new Thickness(4, 0, 10, 0),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = selected ? p.Control : new SolidColorBrush(Colors.Transparent),
                Content = grid,
            };
            var target = tab;
            button.Click += (_, _) => SelectTab(target);
            NavList.Children.Add(button);
        }
    }

    private void RenderCurrentTab()
    {
        SetFooterStatus(null);
        PageScroll.ChangeView(null, 0, null, disableAnimation: true);
        switch (_tab)
        {
            case SettingsTab.General:
                PageHost.Content = BuildGeneralPage();
                break;
            case SettingsTab.Connection:
                PageHost.Content = BuildConnectionPage();
                break;
            case SettingsTab.Notifications:
                RenderNotificationsPage();
                break;
            case SettingsTab.About:
                PageHost.Content = BuildAboutPage();
                break;
        }
    }

    // ---------------- 通用页（即时生效） ----------------

    private UIElement BuildGeneralPage()
    {
        var page = PageContainer(L.T("通用", "General"));

        // 外观
        page.Children.Add(SectionTitle(L.T("外观", "Appearance")));
        var langBox = new ComboBox { Width = 200 };
        langBox.Items.Add(L.T("自动（跟随 HA）", "Auto (follow HA)"));
        langBox.Items.Add("中文");
        langBox.Items.Add("English");
        langBox.SelectedIndex = Math.Max(0, Array.IndexOf(Languages, _settings.Language));
        langBox.SelectionChanged += (_, _) =>
        {
            var next = Languages[Math.Max(0, langBox.SelectedIndex)];
            if (next == _settings.Language)
            {
                return;
            }

            _settings.Language = next;
            _settings.Save();
            SettingsChanged?.Invoke(true);
            RenderNav();
            RenderCurrentTab();
        };
        page.Children.Add(SettingRow(L.T("界面语言", "Language"), langBox));

        page.Children.Add(SectionDivider());

        // 面板
        page.Children.Add(SectionTitle(L.T("面板", "Panel")));
        var widthBox = new NumberBox
        {
            Width = 148,
            Minimum = 300,
            Maximum = 1200,
            SmallChange = 20,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = _settings.Width,
        };
        widthBox.ValueChanged += (_, _) =>
        {
            if (double.IsNaN(widthBox.Value)) return;
            var val = Math.Clamp((int)Math.Round(widthBox.Value), 300, 1200);
            if (val != _settings.Width)
            {
                _settings.Width = val;
                _settings.Save();
                SettingsChanged?.Invoke(false);
            }
        };
        page.Children.Add(SettingRow(L.T("面板宽度", "Panel width"), widthBox));

        var heightBox = new NumberBox
        {
            Width = 148,
            Minimum = 300,
            Maximum = 1600,
            SmallChange = 20,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = _settings.Height,
        };
        heightBox.ValueChanged += (_, _) =>
        {
            if (double.IsNaN(heightBox.Value)) return;
            var val = Math.Clamp((int)Math.Round(heightBox.Value), 300, 1600);
            if (val != _settings.Height)
            {
                _settings.Height = val;
                _settings.Save();
                SettingsChanged?.Invoke(false);
            }
        };
        page.Children.Add(SettingRow(L.T("面板高度", "Panel height"), heightBox));

        var labelBox = new TextBox { Width = 200, Text = _settings.LabelName };
        void CommitLabel()
        {
            var val = labelBox.Text.Trim();
            if (val.Length == 0)
            {
                labelBox.Text = _settings.LabelName;
                return;
            }

            if (val != _settings.LabelName)
            {
                _settings.LabelName = val;
                _settings.Save();
                SettingsChanged?.Invoke(false);
            }
        }

        labelBox.LostFocus += (_, _) => CommitLabel();
        labelBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                CommitLabel();
            }
        };
        page.Children.Add(SettingRow(L.T("主界面标签", "Panel label"), labelBox));

        page.Children.Add(SectionDivider());

        // 系统
        page.Children.Add(SectionTitle(L.T("系统", "System")));
        var startup = InlineToggle(Settings.StartWithWindows, on =>
        {
            try
            {
                Settings.StartWithWindows = on;
                SetFooterStatus(null);
            }
            catch (UnauthorizedAccessException ex)
            {
                SetFooterStatus(ex.Message, error: true);
            }
        });
        page.Children.Add(SettingRow(L.T("开机时启动", "Start with Windows"), startup));

        return page;
    }

    // ---------------- 连接页（显式测试并保存） ----------------

    private UIElement BuildConnectionPage()
    {
        var page = PageContainer(L.T("连接", "Connection"));

        page.Children.Add(SectionTitle("Home Assistant"));

        var urlBox = new TextBox
        {
            Width = 280,
            Text = _settings.Url,
            PlaceholderText = "http://homeassistant.local:8123",
            IsSpellCheckEnabled = false,
        };
        page.Children.Add(SettingRow(L.T("服务器地址", "Server address"), urlBox));

        var tokenBox = new PasswordBox
        {
            Width = 280,
            PlaceholderText = _settings.ProtectedToken.Length > 0
                ? L.T("已保存，留空不改", "Saved, leave empty to keep")
                : "",
        };
        page.Children.Add(SettingRow(
            L.T("长期访问令牌", "Long-lived access token"),
            tokenBox,
            L.T("在 HA 个人资料 → 安全 中创建", "Create in HA Profile → Security")));

        var busy = new ProgressRing { Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed };
        var status = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var save = new Button
        {
            Content = L.T("测试并保存", "Test & save"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            MinWidth = 108,
        };

        save.Click += async (_, _) =>
        {
            status.Text = "";
            var url = urlBox.Text.Trim().TrimEnd('/');
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                status.Foreground = ResourceBrush("SystemFillColorCriticalBrush", 0xFFFF453A);
                status.Text = L.T("地址需以 http:// 或 https:// 开头", "Address must start with http:// or https://");
                return;
            }

            var newToken = tokenBox.Password.Trim();
            var token = newToken.Length > 0 ? newToken : _settings.GetToken();
            if (token.Length == 0)
            {
                status.Foreground = ResourceBrush("SystemFillColorCriticalBrush", 0xFFFF453A);
                status.Text = L.T("请填写长期访问令牌", "Enter a long-lived access token");
                return;
            }

            save.IsEnabled = false;
            busy.Visibility = Visibility.Visible;
            busy.IsActive = true;
            var error = await HaConnection.TestAsync(uri, token);
            busy.IsActive = false;
            busy.Visibility = Visibility.Collapsed;
            save.IsEnabled = true;

            if (error is not null)
            {
                status.Foreground = ResourceBrush("SystemFillColorCriticalBrush", 0xFFFF453A);
                status.Text = error;
                return;
            }

            var reconnect = url != _settings.Url || newToken.Length > 0;
            _settings.Url = url;
            if (newToken.Length > 0)
            {
                _settings.SetToken(newToken);
                tokenBox.Password = "";
                tokenBox.PlaceholderText = L.T("已保存，留空不改", "Saved, leave empty to keep");
            }

            _settings.Save();
            status.Foreground = ResourceBrush("SystemFillColorSuccessBrush", 0xFF30D158);
            status.Text = L.T("已连接并保存", "Connected and saved");
            SettingsChanged?.Invoke(reconnect);
        };

        var actionRow = new Grid { Margin = new Thickness(0, 8, 0, 0), ColumnSpacing = 12 };
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actionRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actionRow.Children.Add(status);
        Grid.SetColumn(busy, 1);
        actionRow.Children.Add(busy);
        Grid.SetColumn(save, 2);
        actionRow.Children.Add(save);
        page.Children.Add(actionRow);

        return page;
    }

    // ---------------- 关于页 ----------------

    private UIElement BuildAboutPage()
    {
        var page = PageContainer(L.T("关于", "About"));

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 4, 0, 4) };
        header.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "HaTray.png"))),
            Stretch = Stretch.Uniform,
            Width = 48,
            Height = 48,
        });
        var titleBlock = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        titleBlock.Children.Add(new TextBlock { Text = "HA Tray", FontSize = 18, FontWeight = FontWeights.SemiBold });
        titleBlock.Children.Add(new TextBlock
        {
            Text = L.T("版本 ", "Version ") + Version,
            FontSize = 13,
            Foreground = ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF),
        });
        header.Children.Add(titleBlock);
        page.Children.Add(header);

        page.Children.Add(SectionDivider());

        page.Children.Add(SettingRow(
            L.T("许可证", "License"),
            new TextBlock
            {
                Text = "MIT",
                FontSize = 14,
                Foreground = ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF),
                VerticalAlignment = VerticalAlignment.Center,
            }));

        page.Children.Add(SettingRow(
            L.T("源代码", "Source"),
            new HyperlinkButton
            {
                Content = "github.com/RomeliFeng/ha-tray",
                NavigateUri = new Uri(RepoUrl),
                Padding = new Thickness(0),
            }));

        return page;
    }

    // ---------------- 共享排版积木 ----------------

    private static StackPanel PageContainer(string title)
    {
        var panel = new StackPanel { Padding = new Thickness(32, 12, 32, 28), Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8),
        });
        return panel;
    }

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 0, 0, 2),
    };

    private static Microsoft.UI.Xaml.Shapes.Rectangle SectionDivider() => new()
    {
        Height = 1,
        Fill = ResourceBrush("DividerStrokeColorDefaultBrush", 0x18FFFFFF),
        Margin = new Thickness(0, 8, 0, 8),
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private static Grid SettingRow(string label, FrameworkElement control, string? description = null)
    {
        var grid = new Grid { ColumnSpacing = 16, MinHeight = 36 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(new TextBlock { Text = label, FontSize = 14, TextWrapping = TextWrapping.Wrap });
        if (description is { Length: > 0 })
        {
            left.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF),
                TextWrapping = TextWrapping.Wrap,
            });
        }

        grid.Children.Add(left);
        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        return grid;
    }

    /// <summary>右侧开关：左字右钮，和现代 Fluent 设置行一致。</summary>
    private static StackPanel InlineToggle(bool isOn, Action<bool> changed)
    {
        var state = new TextBlock
        {
            Text = isOn ? L.T("开", "On") : L.T("关", "Off"),
            FontSize = 14,
            Foreground = ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var sw = new ToggleSwitch
        {
            IsOn = isOn,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        sw.Toggled += (_, _) =>
        {
            state.Text = sw.IsOn ? L.T("开", "On") : L.T("关", "Off");
            changed(sw.IsOn);
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { state, sw },
        };
    }

    private void SetFooterStatus(string? text, bool error = false)
    {
        if (string.IsNullOrEmpty(text))
        {
            FooterStatus.Text = "";
            FooterStatus.Visibility = Visibility.Collapsed;
            return;
        }

        FooterStatus.Foreground = error
            ? ResourceBrush("SystemFillColorCriticalBrush", 0xFFFF453A)
            : ResourceBrush("TextFillColorSecondaryBrush", 0x8CFFFFFF);
        FooterStatus.Text = text;
        FooterStatus.Visibility = Visibility.Visible;
    }

    private static Brush ResourceBrush(string key, uint fallback) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush
            ? brush
            : new SolidColorBrush(ColorHelper.FromArgb(
                (byte)(fallback >> 24), (byte)(fallback >> 16), (byte)(fallback >> 8), (byte)fallback));
}
