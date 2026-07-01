using System;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// TCP 标志位常量。
/// 参考 Go 源码 internal/zctcpip/tcp.go。
/// </summary>
[Flags]
public enum TcpFlags : byte
{
    FIN = 0x01,
    SYN = 0x02,
    RST = 0x04,
    PSH = 0x08,
    ACK = 0x10,
    URG = 0x20,
    SYN_ACK = SYN | ACK,
    FIN_ACK = FIN | ACK,
    ACK_PSH = ACK | PSH,
}
