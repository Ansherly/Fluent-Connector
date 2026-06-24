using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Fluent_Connector.Helpers;
using Fluent_Connector.Models;
using Fluent_Connector.Services;

namespace Fluent_Connector.ViewModels;

/// <summary>
/// ViewModel for the main dashboard page.
/// Manages connection state, log output, and mode switching.
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly ZjuConnectService _zjuConnect;
    private readonly WebLoginService _webLogin;
    private readonly L2tpService _l2tp;
    private readonly ProxyService _proxy;
    private readonly NetworkDetectorService _networkDetector;

    public MainViewModel(
        SettingsService settingsService,
        ZjuConnectService zjuConnect,
        WebLoginService webLogin,
        L2tpService l2tp,
        ProxyService proxy,
        NetworkDetectorService networkDetector)
    {
        _settingsService = settingsService;
        _zjuConnect = zjuConnect;
        _webLogin = webLogin;
        _l2tp = l2tp;
        _proxy = proxy;
        _networkDetector = networkDetector;

        // Wire up zju-connect events
        // Process callbacks fire from threadpool; observable property changes
        // must reach the UI thread, so we dispatch before touching them.
        _zjuConnect.OutputReceived += (_, data) => AppendLog(data);
        _zjuConnect.LoginFailed += (_, _) => Dispatch(HandleLoginFailed);
        _zjuConnect.AccessDenied += (_, _) => Dispatch(HandleAccessDenied);
        _zjuConnect.SmsCodeRequired += (_, _) => HandleSmsCodeRequired();
        _zjuConnect.GraphCheckCodeRequired += (_, _) => HandleGraphCheckCodeRequired();
        _zjuConnect.RandCodeRequired += (_, _) => HandleRandCodeRequired();
        _zjuConnect.Connected += (_, _) => Dispatch(HandleRvnConnected);
        _zjuConnect.ProcessFinished += (_, _) => Dispatch(HandleRvnDisconnected);

        // Wire up web login events
        _webLogin.OutputReceived += (_, data) => AppendLog(data);
        _webLogin.ProcessCompleted += (_, _) => Dispatch(HandleWebLoginCompleted);

        // Wire up L2TP events
        _l2tp.OutputReceived += (_, data) => AppendLog(data);
        _l2tp.ProcessCompleted += (_, _) => Dispatch(HandleL2tpCompleted);

        // Load saved mode
        _selectedMode = ConnectionModeExtensions.FromDisplayName(
            _settingsService.Config.LastMode);
    }

    // ===== Observable Properties =====

    [ObservableProperty]
    private ConnectionMode _selectedMode;

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private string _connectButtonText = "连接服务器";

    [ObservableProperty]
    private bool _isTunMode;

    [ObservableProperty]
    private bool _isProxySet;

    [ObservableProperty]
    private string _proxyButtonText = "设置系统代理";

    [ObservableProperty]
    private bool _showInterfaceSelector;

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    private bool _showTunOption = true;

    public ObservableCollection<string> LogEntries { get; } = new();
    public ObservableCollection<NetworkInterfaceItem> NetworkInterfaces { get; } = new();
    public NetworkInterfaceItem? SelectedInterface { get; set; }

    // ===== Commands =====

    [RelayCommand]
    private void ToggleConnection()
    {
        if (!IsConnected)
            Connect();
        else
            Disconnect();
    }

    [RelayCommand]
    private void ToggleProxy()
    {
        if (!IsProxySet)
        {
            _proxy.SetProxy(_settingsService.Config.HttpPort);
            IsProxySet = true;
            ProxyButtonText = "清除系统代理";
            AppendLog("已设置系统代理");
        }
        else
        {
            _proxy.ClearProxy();
            IsProxySet = false;
            ProxyButtonText = "设置系统代理";
            AppendLog("已清除系统代理");
        }
    }

    [RelayCommand]
    private void ClearLog()
    {
        LogEntries.Clear();
        AppendLog($"Version: {GetVersionString()}", showTime: false);
    }

    [RelayCommand]
    private async Task RunNetworkDiagnosis()
    {
        AppendLog("正在检测网络...");
        var result = await _networkDetector.DetectAsync();
        AppendLog($"网络检测结果 | {result}", showTime: false);
        DiagnosisCompleted?.Invoke(this, result);
    }

    [RelayCommand]
    private async Task CheckForUpdates()
    {
        AppendLog("正在检查更新...");
        var info = await App.UpdateCheckerService.CheckAsync();
        if (info != null)
        {
            UpdateAvailable?.Invoke(this, info);
            AppendLog($"发现新版本 {info.LatestVersion}");
        }
        else
        {
            AppendLog("当前已是最新版本");
        }
    }

    [RelayCommand]
    private void ShowAbout()
    {
        AboutRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void AddStaticRoute()
    {
        if (string.IsNullOrEmpty(_settingsService.Config.L2tpGateway))
        {
            AppendLog("错误：未设置 L2TP 网关地址，请在设置中配置");
            return;
        }
        var ok = StaticRouteHelper.AddZjuRoute(_settingsService.Config.L2tpGateway);
        AppendLog(ok ? "已添加 10.0.0.0/8 静态路由（需要管理员权限）" : "添加路由失败");
    }

    [RelayCommand]
    private void DeleteStaticRoutes()
    {
        var ok = StaticRouteHelper.DeleteZjuRoutes();
        AppendLog(ok ? "已删除所有 10.x.x.x 静态路由（需要管理员权限）" : "删除路由失败");
    }

    [RelayCommand]
    private void CreateL2tpEntry()
    {
        var name = _settingsService.Config.L2tpName;
        if (string.IsNullOrEmpty(name))
        {
            AppendLog("错误：未设置 VPN 条目名称，请在设置中配置");
            return;
        }
        var ok = StaticRouteHelper.CreateL2tpVpnEntry(name);
        AppendLog(ok ? $"已创建 L2TP VPN 条目：{name}（需要管理员权限）" : "创建 L2TP VPN 条目失败");
    }

    partial void OnSelectedModeChanged(ConnectionMode value)
    {
        _settingsService.Config.LastMode = value.ToDisplayName();
        _settingsService.Save();

        // Update UI for mode
        ClearLog();
        AppendLog($"工作模式设置为：{value.ToDisplayName()}");

        switch (value)
        {
            case ConnectionMode.RVPN:
                ShowInterfaceSelector = false;
                ShowTunOption = true;
                IsTunMode = _settingsService.Config.TunMode;
                ConnectButtonText = IsConnected ? "断开服务器" : "连接服务器";
                break;
            case ConnectionMode.WebLogin:
                ShowInterfaceSelector = true;
                ShowTunOption = false;
                RefreshNetworkInterfaces();
                ConnectButtonText = "登录";
                ClearProxyIfSet();
                break;
            case ConnectionMode.L2TP:
                ShowInterfaceSelector = false;
                ShowTunOption = false;
                ConnectButtonText = IsConnected ? "断开 L2TP" : "连接 L2TP";
                ClearProxyIfSet();
                break;
        }
    }

    // ===== Private Methods =====

    private void Connect()
    {
        switch (SelectedMode)
        {
            case ConnectionMode.RVPN:
                ConnectRvn();
                break;
            case ConnectionMode.WebLogin:
                ConnectWebLogin();
                break;
            case ConnectionMode.L2TP:
                ConnectL2tp();
                break;
        }
    }

    private void Disconnect()
    {
        switch (SelectedMode)
        {
            case ConnectionMode.RVPN:
                _zjuConnect.Stop();
                IsConnected = false;
                ConnectButtonText = "连接服务器";
                break;
            case ConnectionMode.WebLogin:
                DisconnectWebLogin();
                break;
            case ConnectionMode.L2TP:
                _l2tp.Disconnect(_settingsService.Config.L2tpName);
                IsConnected = false;
                ConnectButtonText = "连接 L2TP";
                break;
        }
    }

    private void ConnectRvn()
    {
        var config = _settingsService.Config;

        if (string.IsNullOrEmpty(config.ServerAddress))
        {
            AppendLog("错误：服务器地址不能为空");
            return;
        }
        if (string.IsNullOrEmpty(config.Username))
        {
            AppendLog("错误：用户名不能为空");
            return;
        }
        if (string.IsNullOrEmpty(config.Password))
        {
            AppendLog("错误：密码不能为空");
            return;
        }

        var loginDomain = config.AuthName switch
        {
            "IDC 运维账号" => "local",
            "INTL ID" => "radius93482",
            _ => "Radius"
        };

        var configPath = Windows.Storage.ApplicationData.Current.LocalFolder.Path;

        ConnectButtonText = "连接中...";
        AppendLog("正在连接 RVPN...");

        _zjuConnect.Start(
            config,
            IsTunMode,
            loginDomain,
            System.IO.Path.Combine(configPath, "graph_code.jpg"),
            System.IO.Path.Combine(configPath, "client_data.json")
        );
    }

    private void ConnectWebLogin()
    {
        var config = _settingsService.Config;

        if (string.IsNullOrEmpty(config.Username))
        {
            AppendLog("错误：用户名不能为空");
            return;
        }

        var url = config.EnableCustomUrl ? config.CustomUrl :
                  config.IntlUrl ? "https://zjuwlan.intl.zju.edu.cn" :
                  "https://net.zju.edu.cn";

        var interfaceName = SelectedInterface?.Name ?? "默认";

        _webLogin.Login(config.Username, config.Password, interfaceName, url);
        AppendLog($"正在进行网页认证登录，接口：{interfaceName}");
    }

    private void DisconnectWebLogin()
    {
        var config = _settingsService.Config;
        var url = config.EnableCustomUrl ? config.CustomUrl :
                  config.IntlUrl ? "https://zjuwlan.intl.zju.edu.cn" :
                  "https://net.zju.edu.cn";
        var interfaceName = SelectedInterface?.Name ?? "默认";

        _webLogin.Logout(config.Username, interfaceName, url);
        AppendLog($"正在注销网页认证，接口：{interfaceName}");
    }

    private void ConnectL2tp()
    {
        var config = _settingsService.Config;

        if (string.IsNullOrEmpty(config.Username))
        {
            AppendLog("错误：用户名不能为空");
            return;
        }

        _l2tp.Connect(config.L2tpName, config.Username, config.Password);
        AppendLog($"正在连接 L2TP VPN: {config.L2tpName}");
    }

    private void HandleLoginFailed()
    {
        AppendLog("登录失败！请检查设置中的网络账号和密码是否设置正确");
        ConnectButtonText = "连接服务器";
    }

    private void HandleAccessDenied()
    {
        AppendLog("权限不足！请以管理员身份运行程序");
        ConnectButtonText = "连接服务器";
    }

    private void HandleRvnConnected()
    {
        IsConnected = true;
        ConnectButtonText = "断开服务器";
        AppendLog("RVPN 连接成功");

        // Auto-set proxy if configured
        if (_settingsService.Config.AutoSetProxy && !IsProxySet)
            ToggleProxy();
    }

    private void HandleSmsCodeRequired()
    {
        // Will be handled by UI dialog
        AppendLog("需要短信验证码");
        SmsCodeRequested?.Invoke(this, EventArgs.Empty);
    }

    private void HandleGraphCheckCodeRequired()
    {
        AppendLog("需要图形验证码");
        GraphCheckCodeRequested?.Invoke(this, EventArgs.Empty);
    }

    private void HandleRandCodeRequired()
    {
        AppendLog("需要字符验证码");
        RandCodeRequested?.Invoke(this, EventArgs.Empty);
    }

    private void HandleRvnDisconnected()
    {
        if (IsConnected)
        {
            AppendLog("RVPN 断开！");
            IsConnected = false;
            if (IsProxySet)
                ToggleProxy();
        }
        else
        {
            AppendLog("RVPN 连接失败");
        }
        ConnectButtonText = "连接服务器";
    }

    private void HandleWebLoginCompleted()
    {
        // Parse output from weblogin.exe - handled via OutputReceived
    }

    private void HandleL2tpCompleted()
    {
        // Parse output from rasdial - handled via OutputReceived
    }

    private void ClearProxyIfSet()
    {
        if (IsProxySet)
        {
            _proxy.ClearProxy();
            IsProxySet = false;
            ProxyButtonText = "设置系统代理";
        }
    }

    private void RefreshNetworkInterfaces()
    {
        NetworkInterfaces.Clear();
        NetworkInterfaces.Add(new NetworkInterfaceItem("默认", ""));
        foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                continue;
            if (ni.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Ethernet &&
                ni.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Wireless80211)
                continue;

            var ipProps = ni.GetIPProperties();
            foreach (var ip in ipProps.UnicastAddresses)
            {
                if (ip.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    NetworkInterfaces.Add(new NetworkInterfaceItem(ni.Name, ip.Address.ToString()));
                    break;
                }
            }
        }
    }

    public void AppendLog(string message, bool showTime = true)
    {
        // ObservableCollection must be modified on the UI thread.
        // OutputDataReceived events come from a thread-pool thread.
        var dispatcher = App.MainAppWindow?.DispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal,
                () => AppendLog(message, showTime));
            return;
        }

        var line = showTime
            ? $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}"
            : message;

        // Keep max 1000 lines
        if (LogEntries.Count >= 1000)
            LogEntries.RemoveAt(0);

        LogEntries.Add(line);
    }

    private static string GetVersionString()
    {
        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        var os = Environment.OSVersion;
        return $"{ver?.ToString() ?? "1.0.0"}\n{os}";
    }

    /// <summary>
    /// Sends input to the zju-connect process (called from dialog UI).
    /// </summary>
    public void SendRvnInput(string input)
    {
        _zjuConnect.SendInput(input);
    }

    /// <summary>
    /// Dispatches an action to the UI thread if called from a background thread.
    /// </summary>
    private void Dispatch(Action action)
    {
        var dispatcher = App.MainAppWindow?.DispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () => action());
            return;
        }
        action();
    }

    // Events for UI interaction (dialogs)
    public event EventHandler? SmsCodeRequested;
    public event EventHandler? GraphCheckCodeRequested;
    public event EventHandler? RandCodeRequested;
    public event EventHandler<NetworkDetectResult>? DiagnosisCompleted;
    public event EventHandler<UpdateInfo>? UpdateAvailable;
    public event EventHandler? AboutRequested;
}

/// <summary>
/// Represents a network interface option shown in the UI.
/// </summary>
public class NetworkInterfaceItem
{
    public string Name { get; }
    public string IpAddress { get; }

    public NetworkInterfaceItem(string name, string ipAddress)
    {
        Name = name;
        IpAddress = ipAddress;
    }

    public override string ToString() => Name;
}
