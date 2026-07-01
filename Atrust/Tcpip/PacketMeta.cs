using System;
using System.Net;
using System.Net.Sockets;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// TCP/IP 五元组元数据，用于连接跟踪匹配和日志输出。
/// atype: 地址类型（4=IPv4，6=IPv6）
/// protocol: IP 协议号（6=TCP，17=UDP，1=ICMP）
/// </summary>
public readonly struct PacketMeta : IEquatable<PacketMeta>
{
    public int Atype { get; }
    public ProtocolType Protocol { get; }
    public IPAddress SrcIp { get; }
    public IPAddress DstIp { get; }
    public ushort SrcPort { get; }
    public ushort DstPort { get; }

    public PacketMeta(int atype, ProtocolType protocol, IPAddress srcIp, IPAddress dstIp, ushort srcPort, ushort dstPort)
    {
        Atype = atype;
        Protocol = protocol;
        SrcIp = srcIp;
        DstIp = dstIp;
        SrcPort = srcPort;
        DstPort = dstPort;
    }

    /// <summary>
    /// 返回连接跟踪用的唯一键字符串。
    /// 格式: "atype:srcIP:srcPort-dstIP:dstPort"
    /// </summary>
    public string ConntrackKey => $"{Atype}:{SrcIp}:{SrcPort}-{DstIp}:{DstPort}";

    /// <summary>
    /// 返回反向连接键（服务器发回的响应包匹配用）。
    /// </summary>
    public string ReverseConntrackKey => $"{Atype}:{DstIp}:{DstPort}-{SrcIp}:{SrcPort}";

    public bool Equals(PacketMeta other) =>
        Atype == other.Atype && Protocol == other.Protocol &&
        SrcIp.Equals(other.SrcIp) && DstIp.Equals(other.DstIp) &&
        SrcPort == other.SrcPort && DstPort == other.DstPort;

    public override bool Equals(object? obj) => obj is PacketMeta other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Atype, Protocol, SrcIp, DstIp, SrcPort, DstPort);

    public override string ToString() =>
        $"{Protocol} {SrcIp}:{SrcPort} -> {DstIp}:{DstPort}";
}
