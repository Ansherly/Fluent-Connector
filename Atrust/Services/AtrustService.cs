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
using FluentConnector.Atrust.Tcpip;
using FluentConnector.Atrust.Tunnel;

namespace FluentConnector.Atrust.Services;

/// <summary>
/// aTrust VPN 核心服务。高层 API，供 ViewModel 和 UI 层调用。
/// 封装了认证、资源获取、隧道建立、代理启动、数据转发等完整流程。
/// </summary>
public class AtrustService : IDisposable
{
    private Session? _session;
    private L3Tunnel? _tunnel;
    private Socks5Server? _socks5;
    private HttpProxyServer? _httpProxy;
    private NodeSelector? _nodeSelector;
    private RouteTable? _routeTable;
    private ResourceParseResult? _resources;
    private TcpConnectionManager? _tcpManager;
    private List<SerializableCookie> _savedCookies = new();

    private readonly CancellationTokenSource _forwardCts = new();

    private string _username = "";
    private string _password = "";
    private string _server = "rvpn.zju.edu.cn";
    private int _serverPort = 443;
    private int _socks5Port = 11080;
    private int _httpPort = 11081;
    private string _loginDomain = "Radius";
    private string? _deviceId;
    private string? _signKey;

    /// <summary>当前连接状态。</summary>
    public ConnectionState State { get; private set; } = ConnectionState.Disconnected;

    /// <summary>当前用户名。</summary>
    public string Username => _username;

    /// <summary>当前 SID。</summary>
    public string? Sid { get; private set; }

    /// <summary>虚拟 IP。</summary>
    public IPAddress? VirtualIP => _tunnel?.VirtualIP;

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
        int socks5Port, int httpPort, string loginDomain, string? deviceId = null, string? signKey = null,
        List<SerializableCookie>? savedCookies = null)
    {
        _username = username;
        _password = password;
        _server = server;
        _serverPort = serverPort;
        _socks5Port = socks5Port;
        _httpPort = httpPort;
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

            // 确保 deviceId 存在（reportEnv 需要非空 deviceId）
            if (string.IsNullOrEmpty(_deviceId))
                _deviceId = CryptoHelper.GenerateDeviceId();

            // 恢复持久化会话（如果有保存的 cookie，服务端可能返回 isLogin=1 跳过完整认证）
            if (_savedCookies.Count > 0)
            {
                _session.LoadAuthData(_savedCookies, _deviceId);
                Logger.Info("Service", "已加载持久化会话 cookie");
            }

            LoginResult loginResult;

            // 执行登录
            loginResult = await _session.LoginAsync(
                _username,
                _password,
                _loginDomain,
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
            _signKey = _session.PortalProtocolKey; // 使用服务端下发的 portalProtocolKey 作为签名密钥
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

            // Step 5: 建立 L3 隧道
            SetState(ConnectionState.ConnectingTunnel);
            _tunnel = new L3Tunnel(Sid, _deviceId, _signKey, loginResult.Username);

            // 连接到所有节点组
            foreach (var kvp in _resources.NodeGroups)
            {
                var bestNode = _nodeSelector.GetBestNode(kvp.Key);
                if (!string.IsNullOrEmpty(bestNode))
                {
                    await _tunnel.ConnectToNodeGroupAsync(kvp.Key, bestNode);
                }
            }

            Logger.Info("Service", $"隧道建立完成, VIP: {_tunnel.VirtualIP}");

            // Step 5.5: 初始化 TCP 连接管理和包接收循环
            _tcpManager = new TcpConnectionManager();
            _ = PacketReceiveLoopAsync(_forwardCts.Token);

            // Step 6: 启动代理服务器
            SetState(ConnectionState.StartingProxy);
            _socks5 = new Socks5Server(_socks5Port);
            _httpProxy = new HttpProxyServer(_httpPort);

            // 挂载 TCP 转发回调
            _socks5.OnTcpForwardRequested = ForwardTcpConnectionAsync;
            _httpProxy.OnTcpForwardRequested = ForwardTcpConnectionAsync;

            // 挂载自定义 DNS 解析器（优先使用 VPN DNS 映射）
            Func<string, Task<IPAddress>> dnsResolver = async (host) =>
            {
                if (_resources.DnsMappings.TryGetValue(host, out var ip))
                    return ip;
                var addresses = await System.Net.Dns.GetHostAddressesAsync(host);
                return addresses[0];
            };
            _socks5.DnsMapper = dnsResolver;
            _httpProxy.DnsMapper = dnsResolver;

            await _socks5.StartAsync();
            await _httpProxy.StartAsync();

            // Step 7: 连接完成
            SetState(ConnectionState.Connected);
            Logger.Info("Service", $"VPN 连接完成: VIP={_tunnel.VirtualIP}, SOCKS5=:{_socks5Port}, HTTP=:{_httpPort}");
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

        _forwardCts.Cancel();
        _socks5?.Stop();
        _httpProxy?.Stop();
        _tcpManager?.CloseAll();
        _tunnel?.DisconnectAll();
        _session?.Dispose();

        SetState(ConnectionState.Disconnected);
        Logger.Info("Service", "VPN 已断开");
    }

    // ===== 数据转发引擎 =====

    /// <summary>
    /// 包接收循环：从 L3 隧道读取 IP 包 -> 解析 TCP -> 分发给对应连接。
    /// 单协程处理所有连接，通过 TcpConnectionManager.DispatchIncomingPacket 分发。
    /// 收到的响应包（ACK 等）会通过隧道发回服务器。
    /// </summary>
    private async Task PacketReceiveLoopAsync(CancellationToken ct)
    {
        Logger.Info("Tunnel", "包接收循环已启动");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var packet = await _tunnel!.ReadPacketAsync(ct);
                if (packet != null && packet.Length > 0)
                {
                    var response = _tcpManager?.DispatchIncomingPacket(packet);
                    // 将响应包（SYN-ACK 的 ACK、数据 ACK 等）发回隧道
                    if (response != null)
                    {
                        await SendResponsePacketAsync(response);
                    }
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Logger.Debug("Tunnel", $"包接收循环异常: {ex.Message}");
            }
        }
        Logger.Info("Tunnel", "包接收循环已停止");
    }

    /// <summary>
    /// 将 TcpConnection 状态机产生的响应包（ACK、RST 等）发回隧道。
    /// 从完整的 IP 包中解析元数据，调用 L3Tunnel.WritePacketAsync 发送。
    /// </summary>
    private async Task SendResponsePacketAsync(byte[] response)
    {
        try
        {
            var ip = IPv4Packet.FromBytes(response);
            if (ip.Protocol != (byte)System.Net.Sockets.ProtocolType.Tcp)
                return;
            var tcp = TcpPacket.FromBytes(ip.Payload);
            var meta = new PacketMeta(
                atype: 4,
                protocol: System.Net.Sockets.ProtocolType.Tcp,
                srcIp: ip.SourceAddress,
                dstIp: ip.DestinationAddress,
                srcPort: tcp.SourcePort,
                dstPort: tcp.DestinationPort
            );
            await _tunnel!.WritePacketAsync(meta, _routeTable!, _nodeSelector!, response);
        }
        catch (Exception ex)
        {
            Logger.Debug("Tunnel", $"发送响应包异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 转发一条代理 TCP 连接通过 L3 隧道。
    /// 完整流程：SYN -> 等待握手 -> 双向数据中继 -> FIN。
    /// </summary>
    private async Task ForwardTcpConnectionAsync(IPAddress destIp, ushort destPort,
        TcpClient browserClient, CancellationToken ct)
    {
        if (_tcpManager == null || _tunnel == null || _tunnel.VirtualIP == null ||
            _routeTable == null || _nodeSelector == null)
            return;

        try
        {
            // 1. 路由匹配检查
            var protocolStr = "tcp";
            if (!_routeTable.Match(destIp, destPort, protocolStr, out var appId, out var nodeGroupId))
            {
                Logger.Warning("DataPlane", $"路由无匹配, 放弃: {destIp}:{destPort}");
                return;
            }
            Logger.Debug("DataPlane", $"路由匹配: {destIp}:{destPort} -> appId={appId}, nodeGroup={nodeGroupId}");

            // 2. 通过管理器创建 TCP 连接并分配临时端口
            var conn = _tcpManager.CreateConnection(destIp, destPort);
            if (conn == null)
            {
                Logger.Debug("DataPlane", $"无法创建 TCP 连接到 {destIp}:{destPort}");
                return;
            }
            Logger.Debug("DataPlane", $"TCP 连接创建: 本地端口={conn.LocalPort}, 目标={destIp}:{destPort}");

            conn.VirtualIp = _tunnel.VirtualIP;

            using var browserStream = browserClient.GetStream();
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _forwardCts.Token);
            var linkedCt = linkedCts.Token;

            // 2. 创建五元组元数据
            var meta = new PacketMeta(
                atype: 4,
                protocol: ProtocolType.Tcp,
                srcIp: _tunnel.VirtualIP,
                dstIp: destIp,
                srcPort: conn.LocalPort,
                dstPort: destPort
            );

            // 3. 收到远端数据时写回浏览器
            conn.OnDataReceived += data =>
            {
                try
                {
                    if (browserClient.Connected)
                        browserStream.Write(data, 0, data.Length);
                }
                catch { }
            };

            // 4. 远端关闭时关闭浏览器连接
            conn.OnClosed += () =>
            {
                try { browserClient.Close(); } catch { }
            };

            // 5. 发送 SYN 包
            Logger.Debug("Proxy", $"TCP SYN -> {destIp}:{destPort} (本地端口 {conn.LocalPort})");
            var synPacket = conn.SendSyn();
            await _tunnel.WritePacketAsync(meta, _routeTable, _nodeSelector, synPacket);

            // 6. 等待 TCP 握手完成（最多 10 秒）
            bool established = false;
            for (int i = 0; i < 100; i++)
            {
                if (conn.State == TcpState.Established)
                {
                    established = true;
                    break;
                }
                await Task.Delay(100);
            }

            if (!established)
            {
                Logger.Warning("DataPlane", $"TCP 握手超时 (10s): {destIp}:{destPort}, 隧道可能未转发 SYN-ACK");
                return;
            }

            Logger.Debug("DataPlane", $"TCP 连接已建立: {destIp}:{destPort} (本地端口 {conn.LocalPort}), 开始数据中继");

            // 7. 双向数据中继（浏览器 -> 隧道）
            var buffer = new byte[65535];
            long totalBytesToTunnel = 0;
            while (!linkedCt.IsCancellationRequested && browserClient.Connected)
            {
                int bytesRead;
                try
                {
                    bytesRead = await browserStream.ReadAsync(buffer, 0, buffer.Length, linkedCt);
                }
                catch
                {
                    break;
                }

                if (bytesRead == 0) break;

                var payload = bytesRead < buffer.Length ? buffer[..bytesRead] : buffer;
                var ipPacket = conn.SendData(payload);

                if (ipPacket != null)
                {
                    await _tunnel.WritePacketAsync(meta, _routeTable, _nodeSelector, ipPacket);
                    totalBytesToTunnel += bytesRead;
                    Logger.Trace("DataPlane", $"[{conn.LocalPort}] 浏览器->隧道: {bytesRead} 字节 (累计 {totalBytesToTunnel})");
                }
            }

            // 8. 发送 FIN
            Logger.Debug("DataPlane", $"数据中继结束 (发送 {totalBytesToTunnel} 字节, 状态={conn.State}), 发送 FIN -> {destIp}:{destPort}");
            var finPacket = conn.Close();
            if (finPacket != null)
            {
                await _tunnel.WritePacketAsync(meta, _routeTable, _nodeSelector, finPacket);
            }
        }
        catch (Exception ex)
        {
            Logger.Debug("Proxy", $"TCP 转发异常 ({destIp}:{destPort}): {ex.Message}");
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
        _forwardCts.Dispose();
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
    ConnectingTunnel,
    StartingProxy,
    Connected
}
