using System.Runtime.InteropServices;
using HaTray.Ui;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;
using static HaTray.Native.Win32;

namespace HaTray;

internal sealed record TrayMenuItem(string? Text, string? Icon, Action? Action, bool Checked = false, bool Enabled = true)
{
    public static readonly TrayMenuItem Separator = new(null, null, null);
}

/// <summary>
/// 托盘右键菜单：独立的无边框 WinUI 3 亚克力弹出窗口，视觉和主面板（<see cref="FlyoutWindow"/>）完全一致。
/// </summary>
internal sealed class TrayMenuWindow : Window
{
    private const double EdgeGap = 4;
    private const double MinMenuWidth = 156;
    private const double MaxMenuWidth = 260;

    private static readonly FontFamily UiFont = new("Segoe UI Variable Text, Microsoft YaHei UI");

    private readonly nint _hwnd;
    private readonly Grid _root;
    private readonly StackPanel _panel;
    private readonly List<Button> _buttons = [];
    private IReadOnlyList<TrayMenuItem> _items = [];
    private double _measuredTextWidth;
    private bool _hasCheckable;
    private bool _destroying;

    public TrayMenuWindow()
    {
        Title = "HA Tray";
        _hwnd = WindowNative.GetWindowHandle(this);

        _panel = new StackPanel
        {
            Padding = new Thickness(6),
            Spacing = 2,
        };
        _root = new Grid
        {
            IsTabStop = true,
            Children = { _panel },
        };
        _root.KeyDown += OnKeyDown;
        _root.ActualThemeChanged += (_, _) =>
        {
            if (AppWindow.IsVisible && _items.Count > 0)
            {
                BuildItems();
            }
        };
        Palette.AccentChanged += () => DispatcherQueue.TryEnqueue(() =>
        {
            if (AppWindow.IsVisible && _items.Count > 0)
            {
                BuildItems();
            }
        });
        Content = _root;

        SystemBackdrop = new DesktopAcrylicBackdrop();
        var presenter = OverlappedPresenter.Create();
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsResizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += (_, e) =>
        {
            if (!_destroying)
            {
                e.Cancel = true;
                HideMenu();
            }
        };
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(_hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
            {
                HideMenu();
            }
        };
    }

    /// <summary>启动时预热窗口，首次右键弹出无白闪。</summary>
    public void Prime()
    {
        AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 1, 1));
        Activate();
        AppWindow.Hide();
    }

    public void Show(int x, int y, RECT? iconRect, IReadOnlyList<TrayMenuItem> items)
    {
        _items = items;
        BuildItems();
        PositionAndSize(x, y, iconRect);
        AppWindow.Show(true);
        Activate();
        SetForegroundWindow(_hwnd);
        _root.Focus(FocusState.Programmatic);
    }

    public void HideMenu()
    {
        if (AppWindow.IsVisible)
        {
            AppWindow.Hide();
        }
    }

    public void Destroy()
    {
        _destroying = true;
        Close();
    }

    private void BuildItems()
    {
        var p = Palette.For(_root.ActualTheme);
        var buttonStyle = (Style)Application.Current.Resources["MacButtonStyle"];
        _hasCheckable = _items.Any(i => i.Checked);
        _measuredTextWidth = 0;

        _panel.Children.Clear();
        _buttons.Clear();

        foreach (var item in _items)
        {
            if (item.Text is null)
            {
                _panel.Children.Add(new Rectangle
                {
                    Height = 0.5,
                    Fill = p.Separator,
                    Margin = new Thickness(8, 3, 8, 3),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                });
                continue;
            }

            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (_hasCheckable)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            }

            if (item.Icon is not null)
            {
                var icon = Mdi.Icon(item.Icon, 15, p.Text2);
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(icon);
            }

            var label = new TextBlock
            {
                Text = item.Text,
                FontFamily = UiFont,
                FontSize = 13,
                Foreground = p.Text1,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
            };
            // 直接测量 TextBlock 本身，避免隐藏窗口中未应用模板的 Button.Measure 返回 0 宽度导致裁切。
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (label.DesiredSize.Width > _measuredTextWidth)
            {
                _measuredTextWidth = label.DesiredSize.Width;
            }

            Grid.SetColumn(label, 1);
            row.Children.Add(label);

            if (_hasCheckable && item.Checked)
            {
                var check = Mdi.Icon("check", 14, p.Accent);
                check.HorizontalAlignment = HorizontalAlignment.Center;
                check.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
            }

            var button = new Button
            {
                Style = buttonStyle,
                Height = 32,
                Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsEnabled = item.Enabled,
                Content = row,
            };
            var action = item.Action;
            button.Click += (_, _) =>
            {
                HideMenu();
                action?.Invoke();
            };
            _panel.Children.Add(button);
            if (item.Enabled)
            {
                _buttons.Add(button);
            }
        }
    }

    private void PositionAndSize(int x, int y, RECT? iconRect)
    {
        var pt = new POINT { X = x, Y = y };
        if (x == 0 && y == 0)
        {
            GetCursorPos(out pt);
        }

        var monitor = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        GetDpiForMonitor(monitor, 0, out var dpi, out _);
        var scale = dpi / 96.0;

        // 12(panel padding) + 20(button padding) + 16(icon) + 10(gap) + optional 26(check) + 10(extra)
        var chrome = 12 + 20 + 16 + 10 + (_hasCheckable ? 26 : 0) + 10;
        var dipWidth = Math.Clamp(Math.Ceiling(_measuredTextWidth + chrome), MinMenuWidth, MaxMenuWidth);
        var itemCount = _items.Count(i => i.Text is not null);
        var sepCount = _items.Count - itemCount;
        var dipHeight = 12 + (itemCount * 32) + (sepCount * 7) + (Math.Max(0, _items.Count - 1) * 2);

        var work = info.rcWork;
        var mon = info.rcMonitor;
        var gap = (int)Math.Round(EdgeGap * scale);
        var width = Math.Min((int)Math.Ceiling(dipWidth * scale) + 2, mon.Right - mon.Left - (2 * gap));
        var height = Math.Min((int)Math.Ceiling(dipHeight * scale) + 2, mon.Bottom - mon.Top - (2 * gap));

        AppWindow.Resize(new SizeInt32(width, height));
        var size = AppWindow.Size;

        // 优先紧贴托盘图标边缘（不被任务栏上方的 AppBar 监控栏等推高）；按完整屏幕边界防裁切。
        var hasRect = iconRect is { } rect && rect.Right > rect.Left && rect.Bottom > rect.Top;
        var r = iconRect ?? default;
        var anchorX = hasRect ? (r.Left + r.Right) / 2 : pt.X;
        var anchorTop = hasRect ? r.Top : pt.Y;
        var anchorBottom = hasRect ? r.Bottom : pt.Y;
        int posX, posY;

        if (pt.Y >= work.Bottom && work.Bottom < mon.Bottom)
        {
            // 底部任务栏：直接贴托盘图标上边缘
            posX = anchorX - (size.Width / 2);
            posY = anchorTop - size.Height - gap;
        }
        else if (pt.Y < work.Top && work.Top > mon.Top)
        {
            // 顶部任务栏
            posX = anchorX - (size.Width / 2);
            posY = anchorBottom + gap;
        }
        else if (pt.X < work.Left && work.Left > mon.Left)
        {
            // 左侧任务栏
            posX = (hasRect ? r.Right : pt.X) + gap;
            posY = anchorBottom - size.Height;
        }
        else if (pt.X >= work.Right && work.Right < mon.Right)
        {
            // 右侧任务栏
            posX = (hasRect ? r.Left : pt.X) - size.Width - gap;
            posY = anchorBottom - size.Height;
        }
        else
        {
            // 溢出区（^）或其他位置：优先弹在图标/光标上方
            posX = anchorX - (size.Width / 2);
            posY = anchorTop - size.Height - gap;
            if (posY < mon.Top + gap)
            {
                posY = anchorBottom + gap;
            }
        }

        posX = Math.Clamp(posX, mon.Left + gap, mon.Right - size.Width - gap);
        posY = Math.Clamp(posY, mon.Top + gap, mon.Bottom - size.Height - gap);
        AppWindow.Move(new PointInt32(posX, posY));
    }

    private void OnKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            HideMenu();
            e.Handled = true;
            return;
        }

        if (_buttons.Count == 0 || (e.Key != VirtualKey.Down && e.Key != VirtualKey.Up))
        {
            return;
        }

        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(_root.XamlRoot) as Button;
        var index = focused is null ? -1 : _buttons.IndexOf(focused);
        var next = e.Key == VirtualKey.Down
            ? (index + 1) % _buttons.Count
            : (index <= 0 ? _buttons.Count - 1 : index - 1);
        _buttons[next].Focus(FocusState.Keyboard);
        e.Handled = true;
    }
}
