namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// TCP 连接状态枚举，对应 RFC 793 状态转换图。
/// </summary>
public enum TcpState
{
    Closed,
    Listen,
    SynSent,
    SynReceived,
    Established,
    FinWait1,
    FinWait2,
    CloseWait,
    Closing,
    LastAck,
    TimeWait
}
