using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Threading.Tasks;
using FluentConnector.Atrust.Auth;
using FluentConnector.Atrust.Logging;
using FluentConnector.Atrust.Services;
using Fluent_Connector.Models;
using Fluent_Connector.Services;

namespace Fluent_Connector.ViewModels;

/// <summary>
/// 主页 ViewModel。管理 RVPN (aTrust) 连接状态、日志输出和辅助功能。
/// 使用 <see cref="AtrustService"/> 而非外部进程。
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly ProxyService _proxyService;
    private readonly AtrustService _atrust;

    public MainViewModel(SettingsService settingsService, ProxyService proxyService, AtrustService atrust)
    {
        _settingsService = settingsService;
        _proxyService = proxyService;
        _atrust = atrust;

        // 订阅 aTrust 服务事件
        _atrust.StateChanged += state => DispatchOrRun(() =>
        {
            IsConnected = state == ConnectionState.Connected;
            UpdateConnectButton(state);

            StatusText = state switch
            {
                ConnectionState.Disconnected => "未连接",
                ConnectionState.Connecting => "正在连接...",
                ConnectionState.WaitingForCaptcha => "等待图形验证码",
                ConnectionState.WaitingForSms => "等待短信验证码",
                ConnectionState.FetchingResources => "获取资源...",
                ConnectionState.SelectingNodes => "选择节点...",
                ConnectionState.ConnectingTunnel => "建立隧道...",
                ConnectionState.StartingProxy => "启动代理...",
                ConnectionState.Connected => $"已连接 (VIP: {_atrust.VirtualIP})",
                _ => "未知状态"
            };
        });

        _atrust.CaptchaRequired += async imageData =>
        {
            var tcs = new TaskCompletionSource<string>();
            if (!DispatchOrRun(() => CaptchaRequested?.Invoke(imageData, tcs)))
            {
                // 如果 Dispatch 失败，在当前线程直接运行（ContentDialog 可能失败，但值得尝试）
                CaptchaRequested?.Invoke(imageData, tcs);
            }
            return await tcs.Task;
        };

        _atrust.SmsCodeRequired += async () =>
        {
            var tcs = new TaskCompletionSource<string>();
            if (!DispatchOrRun(() => SmsCodeRequested?.Invoke(tcs)))
            {
                SmsCodeRequested?.Invoke(tcs);
            }
            return await tcs.Task;
        };

        _atrust.Connected += () => DispatchOrRun(() =>
        {
            AppendLog("RVPN 连接成功");
            if (_settingsService.Config.AutoSetProxy && !IsProxySet)
                ToggleProxy();
        });

        _atrust.ErrorOccurred += msg => DispatchOrRun(() =>
        {
            AppendLog($"错误: {msg}");
            ConnectButtonText = "连接服务器";
        });

        // 订阅 Logger 事件以在 UI 中显示日志
        Logger.LogReceived += evt =>
        {
            AppendLog(evt.ToString(), false);
        };
    }

    // ===== 可观察属性 =====

    [ObservableProperty]
    private bool _isConnected;

    [ObservableProperty]
    private string _connectButtonText = "连接服务器";

    [ObservableProperty]
    private bool _isProxySet;

    [ObservableProperty]
    private string _proxyButtonText = "设置系统代理";

    [ObservableProperty]
    private string _statusText = "未连接";

    public ObservableCollection<string> LogEntries { get; } = new();

    // ===== 命令 =====

    [RelayCommand]
    private async Task ToggleConnection()
    {
        if (!IsConnected)
            await ConnectAsync();
        else
            Disconnect();
    }

    [RelayCommand]
    private void ToggleProxy()
    {
        if (!IsProxySet)
        {
            _proxyService.SetProxy(_settingsService.Config.HttpPort);
            IsProxySet = true;
            ProxyButtonText = "清除系统代理";
            AppendLog("已设置系统代理");
        }
        else
        {
            _proxyService.ClearProxy();
            IsProxySet = false;
            ProxyButtonText = "设置系统代理";
            AppendLog("已清除系统代理");
        }
    }

    [RelayCommand]
    private void ClearLog()
    {
        LogEntries.Clear();
        AppendLog($"Version: {GetVersionString()}", false);
    }

    [RelayCommand]
    private async Task RunNetworkDiagnosis()
    {
        AppendLog("正在检测网络...");
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync("223.5.5.5", 3000);
            var result = reply.Status == System.Net.NetworkInformation.IPStatus.Success
                ? $"网络正常 (延迟 {reply.RoundtripTime}ms)"
                : $"网络异常: {reply.Status}";
            AppendLog($"网络检测结果: {result}", false);
            DiagnosisCompleted?.Invoke(this, result);
        }
        catch (Exception ex)
        {
            AppendLog($"网络检测失败: {ex.Message}");
        }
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

    // ===== 私有方法 =====

    private async Task ConnectAsync()
    {
        var config = _settingsService.Config;

        if (string.IsNullOrEmpty(config.ServerAddress))
        {
            AppendLog("错误: 服务器地址不能为空");
            return;
        }
        if (string.IsNullOrEmpty(config.Username))
        {
            AppendLog("错误: 用户名不能为空");
            return;
        }
        if (string.IsNullOrEmpty(config.Password))
        {
            AppendLog("错误: 密码不能为空");
            return;
        }

        var loginDomain = config.AuthName switch
        {
            "IDC 运维账号" => "local",
            "INTL ID" => "radius93482",
            _ => "Radius"
        };

        // 反序列化持久化的会话 Cookie
        List<SerializableCookie> savedCookies = new();
        if (!string.IsNullOrEmpty(config.CookiesJson))
        {
            try
            {
                savedCookies = JsonSerializer.Deserialize<List<SerializableCookie>>(config.CookiesJson) ?? new();
            }
            catch { }
        }

        ConnectButtonText = "连接中...";
        AppendLog("正在连接 RVPN...");

        _atrust.Configure(
            config.Username,
            config.Password,
            config.ServerAddress,
            config.ServerPort,
            config.Socks5Port,
            config.HttpPort,
            loginDomain,
            config.DeviceId,
            config.SignKey,
            savedCookies
        );

        await _atrust.ConnectAsync();

        // 连接成功后持久化会话数据
        if (_atrust.State == ConnectionState.Connected)
        {
            if (_atrust.SavedCookies != null)
            {
                config.CookiesJson = JsonSerializer.Serialize(_atrust.SavedCookies);
            }
            config.DeviceId = _atrust.DeviceId;
            config.SignKey = _atrust.SignKey;
            _settingsService.Save();
        }
    }

    private void Disconnect()
    {
        _atrust.Disconnect();
        IsConnected = false;
        ConnectButtonText = "连接服务器";
        AppendLog("RVPN 已断开");
    }

    private void UpdateConnectButton(ConnectionState state)
    {
        ConnectButtonText = state switch
        {
            ConnectionState.Connected => "断开服务器",
            ConnectionState.Disconnected => "连接服务器",
            _ => "连接中..."
        };
    }

    private void ClearProxyIfSet()
    {
        if (IsProxySet)
        {
            _proxyService.ClearProxy();
            IsProxySet = false;
            ProxyButtonText = "设置系统代理";
        }
    }

    public void AppendLog(string message, bool useLoggerTimestamp = true)
    {
        var dispatcher = App.MainAppWindow?.DispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(DispatcherQueuePriority.Normal,
                () => AppendLog(message, useLoggerTimestamp));
            return;
        }

        var line = useLoggerTimestamp
            ? $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}"
            : message;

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
    /// 将操作调度到 UI 线程执行。
    /// 返回 true 表示调度成功（可能尚未执行），false 表示调度失败。
    /// </summary>
    private bool DispatchOrRun(Action action)
    {
        var dispatcher = App.MainAppWindow?.DispatcherQueue;
        if (dispatcher != null && !dispatcher.HasThreadAccess)
        {
            return dispatcher.TryEnqueue(DispatcherQueuePriority.Normal, () => action());
        }
        action();
        return true;
    }

    // ===== 事件（供 UI 订阅）=====
    /// <summary>需要图形验证码，参数为 (图片字节, TaskCompletionSource 用于返回 JSON)。</summary>
    public event Action<byte[], TaskCompletionSource<string>>? CaptchaRequested;
    /// <summary>需要短信验证码，TaskCompletionSource 用于返回验证码。</summary>
    public event Action<TaskCompletionSource<string>>? SmsCodeRequested;
    /// <summary>网络诊断完成。</summary>
    public event EventHandler<string>? DiagnosisCompleted;
    /// <summary>发现新版本。</summary>
    public event EventHandler<UpdateInfo>? UpdateAvailable;
    /// <summary>请求显示关于对话框。</summary>
    public event EventHandler? AboutRequested;
}
