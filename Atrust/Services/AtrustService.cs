using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FluentConnector.Atrust.Auth;
using FluentConnector.Atrust.Logging;
using FluentConnector.Atrust.Proxy;
using FluentConnector.Atrust.Routing;
using FluentConnector.Atrust.Tunnel;

namespace FluentConnector.Atrust.Services;

/// <summary>
/// aTrust VPN 核心服务。
/// 封装了认证、资源获取、SOCKS5 代理启动、TCP 隧道转发等完整流程。
/// 每条代理 TCP 连接通过独立的 TLS 隧道（TcpTunnelConnection）转发到 VPN 节点。
/// 无需手写 TCP/IP 协议栈，无需虚拟网卡。
/// </summary>
public class AtrustService : IDisposable
{
    private Session? _session;
    private Socks5Server? _socks5;
    private NodeSelector? _nodeSelector;
    private RouteTable? _routeTable;
    private ResourceParseResult? _resources;
    private List<SerializableCookie> _savedCookies = new();

    private string _username = "";
    private string _password = "";
    private string _server = "rvpn.zju.edu.cn";
    private int _serverPort = 443;
    private int _socks5Port = 11080;
    private string _loginDomain = "Radius";
    private string? _deviceId;
    private string? _signKey;

    /// <summary>当前连接状态。</summary>
    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    /// <summary>当前用户名。</summary>
    public string Username => _username;

    /// <summary>当前 SID。</summary>
    public string? Sid { get; private set; }

    /// <summary>当前会话的持久化 Cookie。</summary>
    public List<SerializableCookie>? SavedCookies { get; private set; }

    /// <summary>当前设备 ID。</summary>
    public string? DeviceId => _deviceId;

    /// <summary>当前签名密钥（portalProtocolKey）。</summary>
    public string? SignKey => _signKey;

    /// <summary>事件：连接状态变更。</summary>
    public event Action<ConnectionState>? StateChanged;
    /// <summary>事件：需要图形验证码输入，参数为图片字节。</summary>
    public event Func<byte[], Task<string>>? CaptchaRequired;
    /// <summary>事件：需要短信验证码输入，返回用户输入的验证码。</summary>
    public event Func<Task<string>>? SmsCodeRequired;
    /// <summary>事件：连接成功。</summary>
    public event Action? Connected;
    /// <summary>事件：连接失败或断开。</summary>
    public event Action<string>? ErrorOccurred;

    /// <summary>
    /// 配置连接参数。
    /// </summary>
    public void Configure(string username, string password, string server, int serverPort,
        int socks5Port, string loginDomain, string? deviceId = null, string? signKey = null,
        List<SerializableCookie>? savedCookies = null)
    {
        _username = username;
        _password = password;
        _server = server;
        _serverPort = serverPort;
        _socks5Port = socks5Port;
        _loginDomain = loginDomain;
        _deviceId = deviceId;
        _signKey = signKey;
        _savedCookies = savedCookies ?? new List<SerializableCookie>();
    }

    /// <summary>
    /// 连接 VPN。
    /// </summary>
    public async Task ConnectAsync()
    {
        try
        {
            SetState(ConnectionState.Connecting);
            Logger.Info("Service", "开始 VPN 连接...");

            // Step 1: 创建认证会话并登录
            _session = new Session(_server, _loginDomain);

            if (string.IsNullOrEmpty(_deviceId))
                _deviceId = CryptoHelper.GenerateDeviceId();

            if (_savedCookies.Count > 0)
            {
                _session.LoadAuthData(_savedCookies, _deviceId);
                Logger.Info("Service", "已加载持久化会话 cookie");
            }

            var loginResult = await _session.LoginAsync(
                _username, _password, _loginDomain,
                captchaHandler: async (imageData) =>
                {
                    SetState(ConnectionState.WaitingForCaptcha);
                    if (CaptchaRequired != null)
                        return await CaptchaRequired.Invoke(imageData);
                    throw new InvalidOperationException("需要图形验证码但未注册 CaptchaRequired 处理器");
                },
                smsCodeHandler: async () =>
                {
                    SetState(ConnectionState.WaitingForSms);
                    if (SmsCodeRequired != null)
                        return await SmsCodeRequired.Invoke();
                    throw new InvalidOperationException("需要短信验证码但未注册 SmsCodeRequired 处理器");
                },
                deviceId: _deviceId
            );

            Sid = loginResult.Sid;
            _deviceId ??= CryptoHelper.GenerateDeviceId();
            _signKey = _session.PortalProtocolKey;
            SavedCookies = loginResult.Cookies;
            _savedCookies = loginResult.Cookies;

            Logger.Info("Service", $"登录成功: username={loginResult.Username}, sid={Sid}");

            // Step 2: 获取客户端资源
            SetState(ConnectionState.FetchingResources);
            var resourceJson = await _session.ClientResourceAsync();
            _resources = ResourceParser.Parse(resourceJson, _server);

            Logger.Info("Service", $"资源解析完成: {_resources.IpResources.Count} IP资源, {_resources.NodeGroups.Count} 节点组");

            // Step 3: 建立路由表
            _routeTable = new RouteTable(_resources.IpResources);

            // Step 4: 选择最优节点
            SetState(ConnectionState.SelectingNodes);
            _nodeSelector = new NodeSelector();
            await _nodeSelector.UpdateBestNodesAsync(_resources.NodeGroups);

            // Step 5: 启动 SOCKS5 代理
            SetState(ConnectionState.StartingProxy);
            _socks5 = new Socks5Server(_socks5Port);

            // 挂载 TCP 转发回调（每条 SOCKS5 连接通过独立 TCP 隧道转发）
            _socks5.OnTcpForwardRequested = ForwardTcpConnectionAsync;

            // 挂载自定义 DNS 解析器（优先使用 VPN DNS 映射）
            _socks5.DnsMapper = async (host) =>
            {
                if (_resources.DnsMappings.TryGetValue(host, out var ip))
                    return ip;
                var addresses = await System.Net.Dns.GetHostAddressesAsync(host);
                return addresses[0];
            };

            await _socks5.StartAsync();

            // Step 6: 连接完成
            SetState(ConnectionState.Connected);
            Logger.Info("Service", $"VPN 连接完成: SOCKS5=127.0.0.1:{_socks5Port}");
            Connected?.Invoke();
        }
        catch (Exception ex)
        {
            Logger.Error("Service", $"连接失败: {ex.Message}");
            SetState(ConnectionState.Disconnected);
            ErrorOccurred?.Invoke(ex.Message);
        }
    }

    /// <summary>
    /// 断开 VPN。
    /// </summary>
    public void Disconnect()
    {
        Logger.Info("Service", "正在断开 VPN...");

        _socks5?.Stop();
        _session?.Dispose();

        SetState(ConnectionState.Disconnected);
        Logger.Info("Service", "VPN 已断开");
    }

    // ===== TCP 隧道转发 =====

    /// <summary>
    /// 转发一条 SOCKS5 TCP 连接通过 VPN。
    /// 每条连接建立独立的 TLS 隧道到最优 VPN 节点（TCP Tunnel 模式）。
    /// </summary>
    private async Task ForwardTcpConnectionAsync(IPAddress destIp, ushort destPort,
        TcpClient browserClient, CancellationToken ct)
    {
        if (_routeTable == null || _nodeSelector == null)
            return;

        try
        {
            // 1. 路由匹配检查
            if (!_routeTable.Match(destIp, destPort, "tcp", out var appId, out var nodeGroupId))
            {
                Logger.Warning("DataPlane", $"路由无匹配, 放弃: {destIp}:{destPort}");
                return;
            }
            Logger.Debug("DataPlane", $"路由匹配: {destIp}:{destPort} -> appId={appId}, nodeGroup={nodeGroupId}");

            // 2. 获取最优节点地址
            var bestNode = _nodeSelector.GetBestNode(nodeGroupId);
            if (string.IsNullOrEmpty(bestNode))
            {
                Logger.Warning("DataPlane", $"节点组 {nodeGroupId} 无可用节点");
                return;
            }

            // 3. 建立 TCP 隧道连接（独立 TLS 到 VPN 节点）
            Logger.Debug("TcpTunnel", $"创建 TCP 隧道: {destIp}:{destPort} via {bestNode}");
            using var tunnelConn = new TcpTunnelConnection(
                bestNode, destIp, destPort, appId,
                Sid ?? "", _deviceId ?? "", _signKey ?? "", _username);

            await tunnelConn.ConnectAsync(ct);
            Logger.Debug("TcpTunnel", $"TCP 隧道已建立: {destIp}:{destPort}");

            // 4. 双向数据中继
            using var browserStream = browserClient.GetStream();
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var linkedCt = linkedCts.Token;

            // 浏览器 → 隧道
            var relayTask = RelayBrowserToTunnelAsync(browserStream, tunnelConn, linkedCt);

            // 隧道 → 浏览器
            var receiveTask = RelayTunnelToBrowserAsync(tunnelConn, browserStream, linkedCt);

            // 等待任意方向完成
            await Task.WhenAny(relayTask, receiveTask);
            linkedCts.Cancel();

            // 等待另一个方向也结束
            try { await Task.WhenAll(relayTask, receiveTask); } catch { }

            // 5. 关闭隧道
            tunnelConn.Close();
            Logger.Debug("TcpTunnel", $"TCP 隧道关闭: {destIp}:{destPort}");
        }
        catch (Exception ex)
        {
            Logger.Debug("Proxy", $"TCP 转发异常 ({destIp}:{destPort}): {ex.Message}");
        }
    }

    /// <summary>浏览器 → TCP 隧道</summary>
    private static async Task RelayBrowserToTunnelAsync(
        NetworkStream browserStream, TcpTunnelConnection tunnel, CancellationToken ct)
    {
        var buffer = new byte[65535];
        while (!ct.IsCancellationRequested)
        {
            int bytesRead;
            try { bytesRead = await browserStream.ReadAsync(buffer, ct); }
            catch { break; }
            if (bytesRead == 0) break;

            var data = buffer[..bytesRead];
            await tunnel.WriteAsync(data, ct);
        }
    }

    /// <summary>TCP 隧道 → 浏览器</summary>
    private static async Task RelayTunnelToBrowserAsync(
        TcpTunnelConnection tunnel, NetworkStream browserStream, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var data = await tunnel.ReadAsync(ct);
            if (data == null) break;

            await browserStream.WriteAsync(data, ct);
            await browserStream.FlushAsync(ct);
        }
    }

    private void SetState(ConnectionState newState)
    {
        State = newState;
        StateChanged?.Invoke(newState);
    }

    public void Dispose()
    {
        Disconnect();
        _nodeSelector?.Dispose();
        _routeTable = null;
    }
}

/// <summary>
/// VPN 连接状态枚举。
/// </summary>
public enum ConnectionState
{
    Disconnected,
    Connecting,
    WaitingForCaptcha,
    WaitingForSms,
    FetchingResources,
    SelectingNodes,
    StartingProxy,
    Connected
}
