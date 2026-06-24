using Microsoft.UI.Xaml;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Fluent_Connector.Services;

public sealed class TrayService : IDisposable
{
    private const uint WM_TRAY_CALLBACK = 0x8000 + 1001;

    private IntPtr _windowHandle;
    private IntPtr _originalWndProc;
    private IntPtr _currentWndProc;
    private bool _disposed;
    private bool _iconVisible;
    private IntPtr _hIcon;

    public event EventHandler? TrayIconDoubleClick;
    public bool IsVisible => _iconVisible;

    public TrayService(Window window)
    {
        _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);

        _originalWndProc = GetWindowLongPtr(_windowHandle, GWLP_WNDPROC);
        _wndProcDelegate = new WndProcDelegate(WndProc);
        _currentWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
        SetWindowLongPtr(_windowHandle, GWLP_WNDPROC, _currentWndProc);

        _hIcon = ExtractAppIcon();
    }

    public void Show()
    {
        if (_iconVisible) return;
        if (_hIcon == IntPtr.Zero) return;

        var nid = MakeNID();
        Shell_NotifyIconW(NIM_ADD, ref nid);
        _iconVisible = true;
    }

    public void Hide()
    {
        if (!_iconVisible) return;

        var nid = MakeNID();
        Shell_NotifyIconW(NIM_DELETE, ref nid);
        _iconVisible = false;
    }

    public void ShowNotification(string title, string content, bool isWarning = false)
    {
        if (!_iconVisible) Show();

        var nid = MakeNID();
        nid.uFlags |= NIF_INFO;
        nid.dwInfoFlags = isWarning ? NIIF_WARNING : NIIF_INFO;
        nid.uTimeout = 10000;
        nid.szInfo = Limit(content, 255);
        nid.szInfoTitle = Limit(title, 63);

        Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    public void UpdateTooltip(string text)
    {
        if (!_iconVisible) return;

        var nid = MakeNID();
        nid.uFlags |= NIF_TIP;
        nid.szTip = Limit(text, 127);

        Shell_NotifyIconW(NIM_MODIFY, ref nid);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();

        if (_windowHandle != IntPtr.Zero && _originalWndProc != IntPtr.Zero)
            SetWindowLongPtr(_windowHandle, GWLP_WNDPROC, _originalWndProc);

        if (_hIcon != IntPtr.Zero)
            DestroyIcon(_hIcon);

        GC.SuppressFinalize(this);
    }

    private static string Limit(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Length <= max ? s : s[..max];
    }

    private NOTIFYICONDATAW MakeNID()
    {
        return new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _windowHandle,
            uID = 100,
            uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP,
            uCallbackMessage = WM_TRAY_CALLBACK,
            hIcon = _hIcon,
            szTip = "Fluent Connector",
            szInfo = "",
            szInfoTitle = "",
        };
    }

    private static IntPtr ExtractAppIcon()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            var path = p.MainModule?.FileName;
            if (path != null)
                return ExtractAssociatedIcon(p.Handle, path, out _);
        }
        catch { }
        return IntPtr.Zero;
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_TRAY_CALLBACK && (uint)wParam == 100)
        {
            var ev = (uint)lParam;
            if (ev == WM_LBUTTONUP || ev == WM_LBUTTONDBLCLK)
            {
                TrayIconDoubleClick?.Invoke(this, EventArgs.Empty);
                return IntPtr.Zero;
            }
            return IntPtr.Zero;
        }
        return CallWindowProc(_originalWndProc, hwnd, msg, wParam, lParam);
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    private readonly WndProcDelegate _wndProcDelegate;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("shell32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr ExtractAssociatedIcon(IntPtr hInst, string lpIconPath, out ushort lpiIcon);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeout;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    private const int GWLP_WNDPROC = -4;
    private const uint NIM_ADD = 0;
    private const uint NIM_MODIFY = 1;
    private const uint NIM_DELETE = 2;
    private const uint NIF_ICON = 0x0002;
    private const uint NIF_MESSAGE = 0x0001;
    private const uint NIF_TIP = 0x0004;
    private const uint NIF_INFO = 0x0010;
    private const uint NIIF_INFO = 0x01;
    private const uint NIIF_WARNING = 0x02;
    private const uint WM_LBUTTONUP = 0x0202;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
}
