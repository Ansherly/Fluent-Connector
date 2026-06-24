using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Fluent_Connector.Models;
using Fluent_Connector.Services;

namespace Fluent_Connector.ViewModels;

/// <summary>
/// ViewModel for the Settings page.
/// Maps directly to AppConfig properties.
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;

    public SettingsViewModel(SettingsService settingsService)
    {
        _settingsService = settingsService;
        LoadFromConfig();
    }

    // ===== Common Tab =====
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _connectAfterStart;

    // ===== RVPN Tab =====
    [ObservableProperty] private string _protocol = "aTrust";
    [ObservableProperty] private string _authName = "上网账号";
    [ObservableProperty] private string _serverAddress = "rvpn.zju.edu.cn";
    [ObservableProperty] private int _serverPort = 443;
    [ObservableProperty] private int _socks5Port = 11080;
    [ObservableProperty] private int _httpPort = 11081;
    [ObservableProperty] private bool _multiLine = true;
    [ObservableProperty] private bool _proxyAll;
    [ObservableProperty] private bool _hijackDns = true;
    [ObservableProperty] private bool _debugMode;
    [ObservableProperty] private bool _addRoute = true;
    [ObservableProperty] private bool _autoReconnect;
    [ObservableProperty] private int _reconnectTime = 1;
    [ObservableProperty] private bool _autoSetProxy;
    [ObservableProperty] private string _tcpPortForwarding = "";
    [ObservableProperty] private string _udpPortForwarding = "";

    // ===== L2TP Tab =====
    [ObservableProperty] private string _l2tpName = "ZJUVPN";
    [ObservableProperty] private bool _l2tpAutoReconnect;
    [ObservableProperty] private string _l2tpCheckIp = "223.5.5.5";
    [ObservableProperty] private int _l2tpCheckTime = 600;
    [ObservableProperty] private string _l2tpGateway = "10.0.0.1";

    // ===== WebLogin Tab =====
    [ObservableProperty] private bool _intlUrl;
    [ObservableProperty] private bool _enableCustomUrl;
    [ObservableProperty] private string _customUrl = "https://net.zju.edu.cn";

    public List<string> ProtocolOptions { get; } = new() { "aTrust", "EasyConnect" };
    public List<string> AuthNameOptions { get; } = new() { "上网账号", "IDC 运维账号", "INTL ID" };

    [RelayCommand]
    private void LoadFromConfig()
    {
        var c = _settingsService.Config;

        Username = c.Username;
        Password = c.Password;
        AutoStart = c.AutoStart;
        ConnectAfterStart = c.ConnectAfterStart;

        Protocol = c.Protocol;
        AuthName = c.AuthName;
        ServerAddress = c.ServerAddress;
        ServerPort = c.ServerPort;
        Socks5Port = c.Socks5Port;
        HttpPort = c.HttpPort;
        MultiLine = c.MultiLine;
        ProxyAll = c.ProxyAll;
        HijackDns = c.HijackDns;
        DebugMode = c.DebugMode;
        AddRoute = c.AddRoute;
        AutoReconnect = c.AutoReconnect;
        ReconnectTime = c.ReconnectTime;
        AutoSetProxy = c.AutoSetProxy;
        TcpPortForwarding = c.TcpPortForwarding;
        UdpPortForwarding = c.UdpPortForwarding;

        L2tpName = c.L2tpName;
        L2tpAutoReconnect = c.L2tpAutoReconnect;
        L2tpCheckIp = c.L2tpCheckIp;
        L2tpCheckTime = c.L2tpCheckTime;
        L2tpGateway = c.L2tpGateway;

        IntlUrl = c.IntlUrl;
        EnableCustomUrl = c.EnableCustomUrl;
        CustomUrl = c.CustomUrl;
    }

    [RelayCommand]
    private void SaveSettings()
    {
        var c = _settingsService.Config;

        c.Username = Username;
        c.Password = Password;
        c.AutoStart = AutoStart;
        c.ConnectAfterStart = ConnectAfterStart;

        c.Protocol = Protocol;
        c.AuthName = AuthName;
        c.ServerAddress = ServerAddress;
        c.ServerPort = ServerPort;
        c.Socks5Port = Socks5Port;
        c.HttpPort = HttpPort;
        c.MultiLine = MultiLine;
        c.ProxyAll = ProxyAll;
        c.HijackDns = HijackDns;
        c.DebugMode = DebugMode;
        c.AddRoute = AddRoute;
        c.AutoReconnect = AutoReconnect;
        c.ReconnectTime = ReconnectTime;
        c.AutoSetProxy = AutoSetProxy;
        c.TcpPortForwarding = TcpPortForwarding;
        c.UdpPortForwarding = UdpPortForwarding;

        c.L2tpName = L2tpName;
        c.L2tpAutoReconnect = L2tpAutoReconnect;
        c.L2tpCheckIp = L2tpCheckIp;
        c.L2tpCheckTime = L2tpCheckTime;
        c.L2tpGateway = L2tpGateway;

        c.IntlUrl = IntlUrl;
        c.EnableCustomUrl = EnableCustomUrl;
        c.CustomUrl = CustomUrl;

        _settingsService.Save();

        // Handle auto-start registry
        SettingsService.SetAutoStart(AutoStart);

        System.Diagnostics.Debug.WriteLine("Settings saved");
    }
}
