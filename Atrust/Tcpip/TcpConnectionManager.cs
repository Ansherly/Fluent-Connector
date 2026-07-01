using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using FluentConnector.Atrust.Logging;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// TCP 连接管理器。维护所有活跃的代理连接，按五元组键索引。
/// 提供创建连接、收到隧道 IP 包后分发、清理等功能。
/// </summary>
public class TcpConnectionManager : IDisposable
{
    private readonly ConcurrentDictionary<string, TcpConnection> _connections = new();
    private ushort _nextEphemeralPort = 50000;
    private bool _disposed;

    /// <summary>
    /// 创建一个新的 TCP 连接，分配本地临时端口。
    /// </summary>
    public TcpConnection CreateConnection(IPAddress remoteIp, ushort remotePort)
    {
        ushort localPort;
        string key;

        // 查找未使用的临时端口
        do
        {
            localPort = _nextEphemeralPort++;
            if (_nextEphemeralPort > 60000) _nextEphemeralPort = 50000;
            key = $"{remoteIp}:{remotePort}-{localPort}";
        } while (_connections.ContainsKey(key));

        var conn = new TcpConnection(localPort, remoteIp, remotePort);
        if (_connections.TryAdd(key, conn))
        {
            conn.OnClosed += () => RemoveConnection(key);
            return conn;
        }

        conn.Dispose();
        return null!;
    }

    /// <summary>
    /// 根据五元组键查找连接。
    /// </summary>
    public TcpConnection? GetConnection(string key)
    {
        _connections.TryGetValue(key, out var conn);
        return conn;
    }

    /// <summary>
    /// 收到来自 L3 隧道的 IP 包，解析后分发给对应的 TCP 连接。
    /// </summary>
    /// <param name="ipPacket">完整的 IPv4 数据包（含 IP 头部）。</param>
    /// <returns>需要发回隧道的响应 IP 包（如 ACK），若无响应则返回 null。</returns>
    public byte[]? DispatchIncomingPacket(byte[] ipPacket)
    {
        try
        {
            var ip = IPv4Packet.FromBytes(ipPacket);

            // 只处理 TCP
            if (ip.Protocol != (byte)ProtocolType.Tcp)
                return null;

            if (ip.Payload.Length < TcpPacket.HeaderLength)
                return null;

            var tcp = TcpPacket.FromBytes(ip.Payload);

            // 对于收到的包，源和目标互换（服务器 -> 客户端）
            var srcIp = ip.SourceAddress;
            var dstIp = ip.DestinationAddress;
            var srcPort = tcp.SourcePort;
            var dstPort = tcp.DestinationPort;

            // 用"反向"键匹配——这个包是发给我们的连接的
            // 收到的包中 dstPort 应该等于我们分配的 LocalPort
            var reverseKey = $"{srcIp}:{srcPort}-{dstPort}";

            // 同时也尝试标准键
            var standardKey = $"{dstIp}:{dstPort}-{srcPort}";

            if (_connections.TryGetValue(reverseKey, out var conn))
            {
                Logger.Trace("DataPlane", $"分发: {srcIp}:{srcPort} -> {dstIp}:{dstPort} (reverseKey 匹配)");
                return conn.ReceiveTcpSegment(ip.Payload);
            }

            if (_connections.TryGetValue(standardKey, out conn))
            {
                Logger.Trace("DataPlane", $"分发: {srcIp}:{srcPort} -> {dstIp}:{dstPort} (standardKey 匹配)");
                return conn.ReceiveTcpSegment(ip.Payload);
            }

            Logger.Trace("DataPlane", $"未匹配任何连接: {srcIp}:{srcPort} -> {dstIp}:{dstPort}, 活跃连接数={_connections.Count}");
            return null; // 找不到匹配的连接，丢弃
        }
        catch (Exception ex)
        {
            Logger.Debug("DataPlane", $"分发异常: {ex.Message}");
            return null; // 解析失败则静默丢弃
        }
    }

    /// <summary>
    /// 移除并清理指定键的连接。
    /// </summary>
    public void RemoveConnection(string key)
    {
        if (_connections.TryRemove(key, out var conn))
        {
            conn.Dispose();
        }
    }

    /// <summary>
    /// 关闭所有活跃连接。
    /// </summary>
    public void CloseAll()
    {
        var keys = _connections.Keys.ToArray();
        foreach (var key in keys)
        {
            RemoveConnection(key);
        }
    }

    /// <summary>当前活跃连接数。</summary>
    public int ActiveCount => _connections.Count;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseAll();
    }
}
