using System.Runtime.InteropServices;
using Microsoft.Win32;
using static HaTray.Native.Win32;

namespace HaTray.Native;

/// <summary>
/// 通知区域图标。自己建一个不显示的顶层窗口收回调（仅消息窗口收不到 TaskbarCreated 和主题变化的广播）。
/// 图标跟着任务栏深浅色换白 / 黑两套；资源管理器重启后自动重新加图标。
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = WM_USER + 100;
    private const uint IconId = 1;
    private static readonly uint TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    private readonly WndProc _proc;
    private readonly nint _hwnd;
    private nint _icon;
    private string _tooltip;
    private bool _added;

    public TrayIcon(string tooltip)
    {
        _tooltip = tooltip;
        _proc = Proc;
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
            hInstance = GetModuleHandle(null),
            lpszClassName = "HaTrayNotifyWindow",
        };
        RegisterClassEx(ref wc);
        _hwnd = CreateWindowEx(0, wc.lpszClassName, "HA Tray", 0x80000000 /* WS_POPUP */, 0, 0, 0, 0, 0, 0, wc.hInstance, 0);
        LoadIconForTheme();
        Add();
    }

    /// <summary>左键单击或键盘选中图标。</summary>
    public event Action? Invoked;

    /// <summary>右键，参数是屏幕坐标（物理像素）。</summary>
    public event Action<int, int>? ContextMenuRequested;

    public nint Handle => _hwnd;

    public void SetTooltip(string text)
    {
        text = text.Length > 127 ? text[..127] : text;
        if (text == _tooltip)
        {
            return;
        }

        _tooltip = text;
        var nid = Data(NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIcon(NIM_MODIFY, ref nid);
    }

    /// <summary>图标在屏幕上的位置；图标收在「^」溢出区里时取不到。</summary>
    public RECT? GetRect()
    {
        var id = new NOTIFYICONIDENTIFIER { cbSize = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(), hWnd = _hwnd, uID = IconId };
        return Shell_NotifyIconGetRect(ref id, out var r) == 0 ? r : null;
    }

    public void Dispose()
    {
        if (_added)
        {
            var nid = Data(0);
            Shell_NotifyIcon(NIM_DELETE, ref nid);
            _added = false;
        }

        if (_icon != 0)
        {
            DestroyIcon(_icon);
            _icon = 0;
        }

        DestroyWindow(_hwnd);
    }

    private static bool TaskbarIsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("SystemUsesLightTheme") is int v && v != 0;
    }

    private void LoadIconForTheme()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "Assets", TaskbarIsLight() ? "TrayLight.ico" : "TrayDark.ico");
        var size = GetSystemMetricsForDpi(SM_CXSMICON, GetDpiForSystem());
        var icon = LoadImage(0, file, IMAGE_ICON, size, size, LR_LOADFROMFILE);
        if (icon != 0)
        {
            if (_icon != 0)
            {
                DestroyIcon(_icon);
            }

            _icon = icon;
        }
    }

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _hwnd,
        uID = IconId,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tooltip,
        szInfo = "",
        szInfoTitle = "",
    };

    private void Add()
    {
        var nid = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref nid);
        nid.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref nid);
    }

    private nint Proc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == CallbackMessage)
        {
            switch ((int)(lParam & 0xFFFF))
            {
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    Invoked?.Invoke();
                    break;
                case WM_CONTEXTMENU:
                    ContextMenuRequested?.Invoke((short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                    break;
            }

            return 0;
        }

        if (msg == TaskbarCreated)
        {
            Add();
            return 0;
        }

        if (msg == WM_SETTINGCHANGE && lParam != 0 && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet")
        {
            LoadIconForTheme();
            var nid = Data(NIF_ICON);
            Shell_NotifyIcon(NIM_MODIFY, ref nid);
        }

        return DefWindowProc(hwnd, msg, wParam, lParam);
    }
}
