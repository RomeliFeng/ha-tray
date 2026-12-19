using HaTray.Ha;
using HaTray.Model;
using HaTray.Native;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Windows.ApplicationModel.Activation;

namespace HaTray;

/// <summary>
/// 托盘常驻：没有主窗口，只有托盘图标、弹出面板和设置窗口。只允许一个实例。
/// 参数：--demo 用内置假数据，不连 HA；--debug 打开文字调试通道（见 FlyoutWindow.EnableDebug）；
/// --lang=zh / --lang=en 只在这次运行里固定界面语言，不改设置（tools\make-screenshots.ps1 截中英两套图用）。
/// </summary>
public partial class App : Application
{
    private readonly bool _demo = Environment.GetCommandLineArgs().Contains("--demo");
    private readonly Home _home = new();
    private AppInstance? _instance;
    private DesktopNotifications? _notifications;
    private ReminderService? _reminders;
    private Settings _settings = new();
    private TrayIcon? _tray;
    private TrayMenuWindow? _trayMenu;
    private FlyoutWindow? _flyout;
    private SettingsWindow? _settingsWindow;
    private IHomeBackend? _backend;

    public App()
    {
        InitializeComponent();

        // 没人处理的异常写进 %LOCALAPPDATA%\HaTray\crash.log（程序照样退出），排查崩溃用。
        UnhandledException += (_, e) =>
        {
            try
            {
                Directory.CreateDirectory(Settings.DataDir);
                File.AppendAllText(Path.Combine(Settings.DataDir, "crash.log"), $"{DateTime.Now:O}\n{e.Exception}\n{e.Message}\n\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        };
    }

    protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var ui = DispatcherQueue.GetForCurrentThread();
        _instance = AppInstance.FindOrRegisterForKey("HaTray");
        if (!_instance.IsCurrent)
        {
            await _instance.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
            Exit();
            return;
        }

        _instance.Activated += (_, activation) => ui.TryEnqueue(() => HandleActivation(activation));
        _settings = Settings.Load();
        L.Init(Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--lang=", StringComparison.Ordinal))?[7..] ?? _settings.Language);

        _notifications = new DesktopNotifications(ui);
        _notifications.Invoked += OpenNotification;
        _notifications.Register();

        _flyout = new FlyoutWindow(_settings, _home);
        _flyout.SettingsRequested += () => OpenSettings(SettingsTab.Connection);
        _flyout.RemindersRequested += OpenReminders;
        _flyout.RemindersPageRequested += OpenRemindersPage;
        _flyout.ReminderDebug = () => new { error = _reminders?.Error, triggered = _reminders?.Triggered, recent = _reminders?.Recent,
            notificationId = _notifications.LastId, window = _settingsWindow?.NotificationDebugReport };
        _flyout.TestReminder = () => _reminders?.Test() == true;
        _flyout.NotificationTarget = entity => _demo && (_notifications?.Show("HA Tray", entity, ReminderService.ServerKey("demo"), entity, "target") ?? false);
        _flyout.Prime();
        if (Environment.GetCommandLineArgs().Contains("--debug"))
        {
            _flyout.EnableDebug();
        }

        _trayMenu = new TrayMenuWindow();
        _trayMenu.Prime();

        _tray = new TrayIcon("HA Tray");
        _tray.Invoked += () =>
        {
            _trayMenu.HideMenu();
            _flyout.Toggle(_tray.GetRect());
        };
        _tray.ContextMenuRequested += ShowTrayMenu;

        _ = ConnectAsync();
        HandleActivation(AppInstance.GetCurrent().GetActivatedEventArgs());
        if (!_demo && !_settings.IsConfigured)
        {
            OpenSettings(SettingsTab.Connection);
        }
    }

    /// <summary>按当前设置换一个后端：演示数据，或连 HA。</summary>
    private async Task ConnectAsync()
    {
        _reminders?.Dispose();
        _reminders = null;
        var old = _backend;
        _backend = null;
        _flyout!.SetBackend(null);
        if (old is not null)
        {
            old.StatusChanged -= UpdateTrayTooltip;
            try
            {
                await old.DisposeAsync();
            }
            catch (Exception)
            {
            }
        }

        var ui = DispatcherQueue.GetForCurrentThread();
        IHomeBackend? backend = _demo
            ? new DemoBackend(_home, ui, _settings.LabelName)
            : _settings.IsConfigured && _settings.GetToken() is { Length: > 0 } token
                ? new HaSession(_home, ui, new Uri(_settings.Url), token)
                : null;
        _backend = backend;
        if (backend is not null)
        {
            backend.StatusChanged += UpdateTrayTooltip;
        }

        _reminders = new ReminderService(_home, _settings, _notifications!, ui, _demo);
        _flyout.SetBackend(backend);
        UpdateTrayTooltip();
        backend?.Start();
    }

    private void UpdateTrayTooltip()
    {
        if (_tray is null)
        {
            return;
        }

        var text = _backend?.Status switch
        {
            null or ConnectionStatus.Connected => "HA Tray",
            ConnectionStatus.AuthFailed => L.T("HA Tray · 令牌失效", "HA Tray · Invalid token"),
            ConnectionStatus.Disconnected => L.T("HA Tray · 正在重连…", "HA Tray · Reconnecting…"),
            _ => L.T("HA Tray · 正在连接…", "HA Tray · Connecting…"),
        };
        _tray.SetTooltip(text);
    }

    private void HandleActivation(AppActivationArguments args)
    {
        if (args.Kind == ExtendedActivationKind.AppNotification && args.Data is AppNotificationActivatedEventArgs notification)
        {
            _notifications?.HandleActivation(notification);
        }
        else if (args.Data is ILaunchActivatedEventArgs launch)
        {
            var target = launch.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(a => a.StartsWith("--open-entity=", StringComparison.Ordinal));
            if (target is not null)
            {
                OpenNotification(ReminderService.ServerKey(_demo ? "demo" : _settings.Url), target[14..]);
            }
        }
    }

    private void OpenNotification(string server, string entity)
    {
        if (server != ReminderService.ServerKey(_demo ? "demo" : _settings.Url))
        {
            _flyout?.ShowNotice(L.T("这条提醒来自其他 Home Assistant。", "This notification belongs to another Home Assistant."), _tray?.GetRect());
        }
        else if (entity.Length == 0)
        {
            OpenReminders(null);
        }
        else
        {
            _flyout?.ShowEntity(entity, _tray?.GetRect());
        }
    }

    private void OpenReminders(Entity? entity)
    {
        var w = EnsureSettingsWindow(SettingsTab.Notifications);
        if (entity is not null)
        {
            w.OpenNotificationEntity(entity);
        }
        else
        {
            w.SelectTab(SettingsTab.Notifications);
        }

        w.Activate();
    }

    private void OpenRemindersPage(string page)
    {
        var w = EnsureSettingsWindow(SettingsTab.Notifications);
        w.ShowNotificationsPage(page);
        w.Activate();
    }

    private void OpenSettings(SettingsTab tab = SettingsTab.General)
    {
        var w = EnsureSettingsWindow(tab);
        w.SelectTab(tab);
        w.Activate();
    }

    private SettingsWindow EnsureSettingsWindow(SettingsTab initialTab)
    {
        if (_settingsWindow is not null)
        {
            return _settingsWindow;
        }

        _settingsWindow = new SettingsWindow(_settings, _home, () => _backend, () => _reminders, initialTab);
        _settingsWindow.SettingsChanged += reconnect =>
        {
            L.Init(_settings.Language);
            _flyout!.ApplySettings();
            if (reconnect)
            {
                _ = ConnectAsync();
            }
        };
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        return _settingsWindow;
    }

    private void ShowTrayMenu(int x, int y)
    {
        _flyout?.HideFlyout();
        var hasUrl = Uri.TryCreate(_settings.Url, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        _trayMenu?.Show(x, y, _tray?.GetRect(),
        [
            new(L.T("打开面板", "Open panel"), "view-dashboard-outline", () => _flyout?.ShowFlyout(_tray?.GetRect())),
            new(L.T("在网页打开", "Open in browser"), "open-in-new", () =>
            {
                if (uri is not null)
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
            }, Enabled: hasUrl),
            TrayMenuItem.Separator,
            new(L.T("设置…", "Settings…"), "cog-outline", () => OpenSettings(SettingsTab.General)),
            TrayMenuItem.Separator,
            new(L.T("退出", "Exit"), "logout", Quit),
        ]);
    }

    private async void Quit()
    {
        try
        {
            _trayMenu?.Destroy();
            _trayMenu = null;
            _settingsWindow?.Close();
            _settingsWindow = null;
            _reminders?.Dispose();
            if (_backend is { } b)
            {
                _backend = null;
                b.StatusChanged -= UpdateTrayTooltip;
                try
                {
                    await b.DisposeAsync();
                }
                catch (Exception)
                {
                }
            }
        }
        finally
        {
            _notifications?.Dispose();
            _tray?.Dispose();
            _tray = null;
            _instance?.UnregisterKey();
            Exit();
        }
    }
}
