using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.Generic;
using Fluent_Connector.Models;
using Fluent_Connector.Services;

namespace Fluent_Connector.ViewModels;

/// <summary>
/// 设置页 ViewModel。当前仅包含 RVPN (aTrust) 相关设置。
/// </summary>
public partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;

    public SettingsViewModel(SettingsService settingsService)
    {
        _settingsService = settingsService;
        LoadFromConfig();
    }

    // ===== 通用设置 =====
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _autoStart;
    [ObservableProperty] private bool _connectAfterStart;

    // ===== RVPN 设置 =====
    [ObservableProperty] private string _protocol = "aTrust";
    [ObservableProperty] private string _authName = "上网账号";
    [ObservableProperty] private string _serverAddress = "rvpn.zju.edu.cn";
    [ObservableProperty] private int _serverPort = 443;
    [ObservableProperty] private int _socks5Port = 11080;
    [ObservableProperty] private int _httpPort = 11081;
    [ObservableProperty] private bool _proxyAll;
    [ObservableProperty] private bool _autoReconnect;
    [ObservableProperty] private int _reconnectTime = 1;
    [ObservableProperty] private bool _autoSetProxy;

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
        ProxyAll = c.ProxyAll;
        AutoReconnect = c.AutoReconnect;
        ReconnectTime = c.ReconnectTime;
        AutoSetProxy = c.AutoSetProxy;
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
        c.ProxyAll = ProxyAll;
        c.AutoReconnect = AutoReconnect;
        c.ReconnectTime = ReconnectTime;
        c.AutoSetProxy = AutoSetProxy;

        _settingsService.Save();
        SettingsService.SetAutoStart(AutoStart);

        System.Diagnostics.Debug.WriteLine("Settings saved");
    }
}
