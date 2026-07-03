using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using FluentConnector.Atrust.Logging;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// 单条 TCP 连接状态机。为通过 L3 隧道的每个代理连接维护一个实例。
/// 负责构建 IP+TCP 数据包、追踪序列号、处理状态转换。
/// 参考 Go 源码 stack/gvisor/ 中的连接处理逻辑。
/// </summary>
public class TcpConnection : IDisposable
{
    private readonly object _stateLock = new();
    private TcpState _state = TcpState.Closed;

    /// <summary>当前 TCP 状态。</summary>
    public TcpState State
    {
        get { lock (_stateLock) return _state; }
        private set
        {
            lock (_stateLock)
            {
                if (_state == value) return;
                _state = value;

                if (value == TcpState.Established)
                    _establishedTcs.TrySetResult(true);
                else if (value >= TcpState.CloseWait)
                    _establishedTcs.TrySetResult(false);
            }
        }
    }

    /// <summary>本端序列号（客户端视角）。</summary>
    public uint LocalSeqNum { get; private set; }
    /// <summary>远端序列号（服务器视角）。</summary>
    public uint RemoteSeqNum { get; private set; }
    /// <summary>本端临时端口（由管理器分配）。</summary>
    public ushort LocalPort { get; }
    /// <summary>远端 IP。</summary>
    public IPAddress RemoteIp { get; }
    /// <summary>远端端口。</summary>
    public ushort RemotePort { get; }
    /// <summary>虚拟 IP（由 aTrust 服务器分配）。</summary>
    public IPAddress VirtualIp { get; set; } = IPAddress.None;
    /// <summary>连接跟踪键。</summary>
    public string Key => $"{RemoteIp}:{RemotePort}-{LocalPort}";

    /// <summary>
    /// 异步等待连接建立（SYN-ACK 到达），支持超时。
    /// 返回 true 表示已建立，false 表示超时或连接关闭。
    /// </summary>
    public async Task<bool> WaitForEstablishedAsync(int timeoutMs = 10000)
    {
        if (_state == TcpState.Established)
            return true;
        if (_state >= TcpState.CloseWait)
            return false;

        var completedTask = await Task.WhenAny(_establishedTcs.Task, Task.Delay(timeoutMs));
        return completedTask == _establishedTcs.Task && _establishedTcs.Task.Result;
    }

    /// <summary>收到数据时回调，参数为 TCP 负载。</summary>
    public Action<byte[]>? OnDataReceived { get; set; }
    /// <summary>连接关闭时回调。</summary>
    public Action? OnClosed { get; set; }

    private bool _disposed;
    private readonly TaskCompletionSource<bool> _establishedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 创建新 TCP 连接状态机。
    /// </summary>
    public TcpConnection(ushort localPort, IPAddress remoteIp, ushort remotePort)
    {
        LocalPort = localPort;
        RemoteIp = remoteIp;
        RemotePort = remotePort;
        LocalSeqNum = (uint)Random.Shared.NextInt64();
    }

    /// <summary>
    /// 构建 SYN 数据包，状态迁移至 SynSent。
    /// </summary>
    public byte[] SendSyn()
    {
        lock (_stateLock)
        {
            if (_state != TcpState.Closed)
                throw new InvalidOperationException($"当前状态 {_state} 不允许发 SYN");

            _state = TcpState.SynSent;
        }

        return BuildIpPacket(new byte[0], TcpFlags.SYN, LocalSeqNum, 0);
    }

    /// <summary>
    /// 收到 SYN-ACK 后迁至 Established，返回 ACK 数据包。
    /// </summary>
    public byte[]? OnSynAckReceived(uint remoteSeqNum, uint ackNum)
    {
        lock (_stateLock)
        {
            if (_state != TcpState.SynSent)
            {
                // 非 SYN_SENT 状态收到 SYN-ACK，发 RST
                return BuildIpPacket(new byte[0], TcpFlags.RST, LocalSeqNum, 0);
            }

            RemoteSeqNum = remoteSeqNum;
            LocalSeqNum = ackNum; // 对端确认了我们的 SYN
            _state = TcpState.Established;
        }

        return BuildIpPacket(new byte[0], TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);
    }

    /// <summary>
    /// 发送数据（PSH+ACK），自动递增序列号。
    /// </summary>
    public byte[]? SendData(byte[] payload)
    {
        lock (_stateLock)
        {
            if (_state != TcpState.Established && _state != TcpState.CloseWait)
                return null; // 非可发送状态，丢弃

            var pkt = BuildIpPacket(payload, TcpFlags.ACK | TcpFlags.PSH, LocalSeqNum, RemoteSeqNum);
            LocalSeqNum += (uint)payload.Length;
            return pkt;
        }
    }

    /// <summary>
    /// 处理收到的 TCP 报文段，根据当前状态做状态转换并返回响应包（如有）。
    /// </summary>
    public byte[]? ReceiveTcpSegment(byte[] tcpSegment)
    {
        var parsed = TcpPacket.FromBytes(tcpSegment);
        var flags = parsed.Flags;
        var seqNum = parsed.SequenceNumber;
        var ackNum = parsed.AcknowledgmentNumber;
        var payload = parsed.Payload;
        var payloadLen = payload.Length;

        lock (_stateLock)
        {
            Logger.Trace("TcpConn", $"[{LocalPort}] 收到 TCP: {RemoteIp}:{RemotePort} flags={parsed.Flags} seq={seqNum} ack={ackNum} len={payloadLen} (state={_state})");

            // SYN-ACK 处理（服务器响应我们的 SYN）
            if (flags.HasFlag(TcpFlags.SYN) && flags.HasFlag(TcpFlags.ACK) && _state == TcpState.SynSent)
            {
                RemoteSeqNum = seqNum + 1;
                LocalSeqNum = ackNum;
                _state = TcpState.Established;
                Logger.Debug("DataPlane", $"[{LocalPort}] SYN-ACK 收到, 握手完成 -> Established (seq={RemoteSeqNum}, ack={LocalSeqNum})");
                return BuildIpPacket(new byte[0], TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);
            }

            // SYN 处理（服务器主动发 SYN，极少见）
            if (flags.HasFlag(TcpFlags.SYN) && _state == TcpState.Listen)
            {
                RemoteSeqNum = seqNum + 1;
                LocalSeqNum = 1;
                _state = TcpState.SynReceived;
                Logger.Debug("DataPlane", $"[{LocalPort}] 收到 SYN, 进入 SynReceived");
                return BuildIpPacket(new byte[0], TcpFlags.SYN | TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);
            }

            // 数据处理
            if (payloadLen > 0)
            {
                RemoteSeqNum = seqNum + (uint)payloadLen;
                LocalSeqNum = ackNum;

                Logger.Trace("DataPlane", $"[{LocalPort}] 收到数据: {payloadLen} 字节 (seq={seqNum}, ack={ackNum})");

                var dataCopy = new byte[payloadLen];
                Array.Copy(payload, 0, dataCopy, 0, payloadLen);
                OnDataReceived?.Invoke(dataCopy);

                return BuildIpPacket(new byte[0], TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);
            }

            // FIN 处理
            if (flags.HasFlag(TcpFlags.FIN))
            {
                RemoteSeqNum = seqNum + 1;
                LocalSeqNum = ackNum;
                Logger.Debug("DataPlane", $"[{LocalPort}] FIN 收到 (state={_state})");

                switch (_state)
                {
                    case TcpState.Established:
                        _state = TcpState.CloseWait;
                        OnClosed?.Invoke();
                        Logger.Debug("DataPlane", $"[{LocalPort}] Established -> CloseWait");
                        return BuildIpPacket(new byte[0], TcpFlags.FIN | TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);

                    case TcpState.FinWait1:
                        _state = TcpState.Closing;
                        Logger.Debug("DataPlane", $"[{LocalPort}] FinWait1 -> Closing");
                        return BuildIpPacket(new byte[0], TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);

                    case TcpState.FinWait2:
                        _state = TcpState.TimeWait;
                        OnClosed?.Invoke();
                        Logger.Debug("DataPlane", $"[{LocalPort}] FinWait2 -> TimeWait");
                        return BuildIpPacket(new byte[0], TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);

                    default:
                        return BuildIpPacket(new byte[0], TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);
                }
            }

            // ACK 处理（空 ACK，仅确认）
            if (flags.HasFlag(TcpFlags.ACK))
            {
                switch (_state)
                {
                    case TcpState.FinWait1:
                        _state = TcpState.FinWait2;
                        Logger.Debug("DataPlane", $"[{LocalPort}] FinWait1 -> FinWait2 (空 ACK)");
                        break;
                    case TcpState.Closing:
                        _state = TcpState.TimeWait;
                        OnClosed?.Invoke();
                        Logger.Debug("DataPlane", $"[{LocalPort}] Closing -> TimeWait (空 ACK)");
                        break;
                    case TcpState.LastAck:
                        _state = TcpState.Closed;
                        OnClosed?.Invoke();
                        Logger.Debug("DataPlane", $"[{LocalPort}] LastAck -> Closed (连接已关闭)");
                        break;
                }
                LocalSeqNum = ackNum;
            }

            // RST 处理
            if (flags.HasFlag(TcpFlags.RST))
            {
                Logger.Debug("DataPlane", $"[{LocalPort}] RST 收到 (state={_state}), 连接复位");
                _state = TcpState.Closed;
                OnClosed?.Invoke();
            }

            return null; // 无需响应
        }
    }

    /// <summary>
    /// 主动关闭连接，发 FIN 包。
    /// </summary>
    public byte[]? Close()
    {
        lock (_stateLock)
        {
            if (_state != TcpState.Established && _state != TcpState.CloseWait)
                return null;

            var finState = _state == TcpState.CloseWait ? TcpState.LastAck : TcpState.FinWait1;
            _state = finState;

            return BuildIpPacket(new byte[0], TcpFlags.FIN | TcpFlags.ACK, LocalSeqNum, RemoteSeqNum);
        }
    }

    /// <summary>
    /// 构建完整的 IPv4 + TCP 数据包。
    /// </summary>
    private byte[] BuildIpPacket(byte[] payload, TcpFlags flags, uint seqNum, uint ackNum)
    {
        // 构建 TCP 报文段
        // PseudoHeaderSum 计算伪头部中 IP + 协议部分的和，
        // TCP 段长度由 TcpPacket.Build 内部加上。
        var pseudoSum = InternetChecksum.PseudoHeaderSum(
            VirtualIp.GetAddressBytes(),
            RemoteIp.GetAddressBytes(),
            6); // TCP 协议号

        var tcpSegment = TcpPacket.Build(
            LocalPort, RemotePort,
            seqNum, ackNum,
            flags, 65535,
            payload, pseudoSum);

        // 构建 IPv4 数据包
        return IPv4Packet.Create(ProtocolType.Tcp, VirtualIp, RemoteIp, tcpSegment).Buffer;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        OnDataReceived = null;
        OnClosed = null;
    }
}
