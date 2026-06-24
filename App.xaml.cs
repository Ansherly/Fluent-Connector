using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using Fluent_Connector.Pages;
using Fluent_Connector.Services;
using Fluent_Connector.ViewModels;

namespace Fluent_Connector;

public partial class App : Application
{
    /// <summary>
    /// Reference to the main window, used by pages for dialog pickers.
    /// </summary>
    public static Window? MainAppWindow { get; private set; }

    // === Service instances (simple DI container) ===
    public static SettingsService SettingsService { get; } = new();
    public static ZjuConnectService ZjuConnectService { get; } = new();
    public static WebLoginService WebLoginService { get; } = new();
    public static L2tpService L2tpService { get; } = new();
    public static ProxyService ProxyService { get; } = new();
    public static NetworkDetectorService NetworkDetectorService { get; } = new();
    public static UpdateCheckerService UpdateCheckerService { get; } = new();

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        MainAppWindow = new MainWindow();
        MainAppWindow.Activate();
    }
}
