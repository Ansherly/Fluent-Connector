using Microsoft.UI.Xaml;
using FluentConnector.Atrust.Services;

namespace Fluent_Connector;

public partial class App : Application
{
    /// <summary>
    /// 主窗口引用，供页面用于对话框等操作。
    /// </summary>
    public static Window? MainAppWindow { get; private set; }

    // === 服务实例（简易 DI） ===
    /// <summary>设置持久化服务。</summary>
    public static Services.SettingsService SettingsService { get; } = new();
    /// <summary>网络检测服务。</summary>
    public static Services.NetworkDetectorService NetworkDetectorService { get; } = new();
    /// <summary>更新检查服务。</summary>
    public static Services.UpdateCheckerService UpdateCheckerService { get; } = new();
    /// <summary>系统代理配置服务。</summary>
    public static Services.ProxyService ProxyService { get; } = new();

    /// <summary>
    /// aTrust VPN 核心服务。替换了旧的 ZjuConnectService / WebLoginService / L2tpService。
    /// </summary>
    public static AtrustService AtrustService { get; } = new();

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
