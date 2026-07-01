using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Fluent_Connector.Pages;
using Fluent_Connector.Services;
using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;

namespace Fluent_Connector;

public sealed partial class MainWindow : Window
{
    private readonly NavItem[] _navItems =
    [
        new() { Content = "主页", Tag = "home", Icon = new SymbolIcon(Symbol.Home) },
        new() { Content = "设置", Tag = "settings", Icon = new SymbolIcon(Symbol.Setting) },
    ];

    private TrayService? _trayService;

    public MainWindow()
    {
        InitializeComponent();

        Title = "Fluent Connector";
        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
    }

    private void NavView_Loaded(object sender, RoutedEventArgs e)
    {
        NavView.MenuItemsSource = _navItems;
        NavView.SelectedItem = _navItems[0];
        ContentFrame.Navigate(typeof(MainPage), null);

        SetupTrayIcon();
    }

    private void SetupTrayIcon()
    {
        try
        {
            _trayService = new TrayService(this);

            _trayService.TrayIconDoubleClick += (_, _) =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    ShowWindow(GetNativeHandle(), SW_SHOW);
                    // Bring window to foreground
                    SetForegroundWindow(GetNativeHandle());
                });
            };

            _trayService.Show();
        }
        catch
        {
            System.Diagnostics.Debug.WriteLine("Tray icon unavailable");
        }
    }

    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is string tag)
        {
            var targetType = tag switch
            {
                "home" => typeof(MainPage),
                "settings" => typeof(SettingsPage),
                _ => typeof(MainPage)
            };

            if (ContentFrame.CurrentSourcePageType != targetType)
                ContentFrame.Navigate(targetType, null);
        }
    }

    /// <summary>
    /// Minimizes to tray instead of closing.
    /// Call this from page when user clicks "exit".
    /// </summary>
    public void MinimizeToTray()
    {
        ShowWindow(GetNativeHandle(), SW_HIDE);
    }

    /// <summary>
    /// Shows a notification via the tray icon.
    /// </summary>
    public void ShowNotification(string title, string content, bool isWarning = false)
    {
        _trayService?.ShowNotification(title, content, isWarning);
    }

    /// <summary>
    /// Gets the native Win32 window handle.
    /// </summary>
    private IntPtr GetNativeHandle()
    {
        return WinRT.Interop.WindowNative.GetWindowHandle(this);
    }

    // Win32 API for window visibility
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private const int SW_HIDE = 0;
    private const int SW_SHOW = 5;
}

internal class NavItem
{
    public string Content { get; set; } = "";
    public string Tag { get; set; } = "";
    public IconElement? Icon { get; set; }
}
