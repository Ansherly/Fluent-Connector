using System;
using System.Collections.Concurrent;
using System.Net;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentConnector.Atrust.Logging;
using FluentConnector.Atrust.Routing;
using FluentConnector.Atrust.Tcpip;

namespace FluentConnector.Atrust.Tunnel;

/// <summary>
/// L3 隧道管理器：维护到各节点组的隧道连接、路由的写分派。
/// 参考 Go 源码 client/atrust/l3tunnel.go。
/// </summary>
public class L3Tunnel : IDisposable
{
    private readonly ConcurrentDictionary<string, L3TunnelConnection> _connections = new();
    private readonly string _sid;
    private readonly string _deviceId;
    private readonly string _signKeyHex;
    private readonly string _username;
    private readonly CancellationTokenSource _cts = new();
    private bool _disposed;

    /// <summary>合并所有连接数据的 Channel，由 ReadPacketAsync 消费。</summary>
    private readonly Channel<byte[]> _mergedPackets = Channel.CreateBounded<byte[]>(
        new BoundedChannelOptions(512) { FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true, SingleWriter = false });

    /// <summary>当前虚拟 IP。</summary>
    public IPAddress? VirtualIP { get; private set; }

    /// <summary>当虚拟 IP 分配时触发。</summary>
    public event Action<IPAddress>? OnVirtualIpAssigned;

    /// <summary>是否至少有一个隧道连�已建立。</summary>
    public bool IsConnected => !_connections.IsEmpty;

    /// <summary>活跃隧道连接数。</summary>
    public int ActiveConnections => _connections.Count;

    public L3Tunnel(string sid, string deviceId, string signKeyHex, string username)
    {
        _sid = sid;
        _deviceId = deviceId;
        _signKeyHex = signKeyHex;
        _username = username;
    }

    /// <summary>
    /// 连接到指定节点组的��优节点。
    /// </summary>
    public async Task ConnectToNodeGroupAsync(string nodeGroupId, string nodeAddress)
    {
        if (_connections.ContainsKey(nodeGroupId))
        {
            Logger.Debug("Tunnel", $"节点组 {nodeGroupId} 已有连接");
            return;
        }

        var conn = new L3TunnelConnection(nodeAddress, _sid, _deviceId, _signKeyHex, _username,
            _mergedPackets.Writer);
        conn.OnVirtualIpAssigned += ip =>
        {
            VirtualIP = ip;
            OnVirtualIpAssigned?.Invoke(ip);
        };
        conn.OnDisconnected += () =>
        {
            Logger.Warning("Tunnel", $"节点组 {nodeGroupId} 连接断开");
            _connections.TryRemove(nodeGroupId, out _);
        };

        await conn.ConnectAsync();
        _connections[nodeGroupId] = conn;
        Logger.Info("Tunnel", $"节点组 {nodeGroupId} 连接已建立 -> {nodeAddress}");
    }

    /// <summary>
    /// 找到匹配的节点组，发送 IP 数据包。
    /// </summary>
    public async Task<bool> WritePacketAsync(PacketMeta meta, RouteTable routeTable, NodeSelector nodeSelector, byte[] ipPacket)
    {
        // 路由匹配
        var protocol = meta.Protocol == System.Net.Sockets.ProtocolType.Tcp ? "tcp"
            : meta.Protocol == System.Net.Sockets.ProtocolType.Udp ? "udp" : "all";

        if (!routeTable.Match(meta.DstIp, meta.DstPort, protocol, out var appId, out var nodeGroupId))
        {
            Logger.Debug("Tunnel", $"没有匹配的路由: {meta}");
            return false;
        }

        // 找最优节点
        var bestNode = nodeSelector.GetBestNode(nodeGroupId);
        if (string.IsNullOrEmpty(bestNode))
        {
            Logger.Warning("Tunnel", $"节点组 {nodeGroupId} 没有可用节点");
            return false;
        }

        Logger.Trace("Tunnel", $"路由决策: {meta} -> appId={appId}, nodeGroup={nodeGroupId}, node={bestNode}, 包大小={ipPacket.Length} 字节");

        // 确保有连接
        if (!_connections.TryGetValue(nodeGroupId, out var conn))
        {
            await ConnectToNodeGroupAsync(nodeGroupId, bestNode);
            conn = _connections[nodeGroupId];
        }

        // 通过隧道发送
        await conn.WritePacketAsync(meta, appId, nodeGroupId, ipPacket, _cts.Token);
        return true;
    }

    /// <summary>
    /// 从任意隧道连接读取下一个 IP 数据包。
    /// 所有连接的数据合并到单一 Channel，消除逐连接阻塞。
    /// </summary>
    public async Task<byte[]> ReadPacketAsync(CancellationToken ct = default)
    {
        using var combined = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
        return await _mergedPackets.Reader.ReadAsync(combined.Token);
    }

    /// <summary>
    /// 断开所有隧道连接。
    /// </summary>
    public void DisconnectAll()
    {
        _cts.Cancel();
        _mergedPackets.Writer.TryComplete();
        foreach (var conn in _connections.Values)
        {
            conn.Dispose();
        }
        _connections.Clear();
        Logger.Info("Tunnel", "所有隧道连接已断开");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DisconnectAll();
        _cts.Dispose();
    }
}
