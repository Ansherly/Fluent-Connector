using System;
using System.Net;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// TCP 报文段构建/解析工具。
/// 封装标准 TCP 头部操作，支持 FLAG 设置和校验和计算。
/// 参考 Go 源码 internal/zctcpip/tcp.go。
/// </summary>
public class TcpPacket
{
    /// <summary>TCP 头部固定长度（无选项）。</summary>
    public const int HeaderLength = 20;

    private readonly byte[] _buffer;
    private readonly int _headerLen;

    private TcpPacket(byte[] buffer, int headerLen)
    {
        _buffer = buffer;
        _headerLen = headerLen;
    }

    /// <summary>
    /// 从字节数组解析 TCP 报文段。
    /// </summary>
    public static TcpPacket FromBytes(byte[] data)
    {
        if (data.Length < HeaderLength)
            throw new ArgumentException($"TCP 报文段至少需要 {HeaderLength} 字节", nameof(data));
        var dataOffset = (data[12] >> 4) * 4;
        if (dataOffset < HeaderLength || dataOffset > data.Length)
            throw new ArgumentException("无效的 TCP 数据偏移", nameof(data));
        return new TcpPacket(data, dataOffset);
    }

    /// <summary>
    /// 构建一个新的 TCP 报文段（仅 20 字节头部，无选项）。
    /// </summary>
    public static byte[] Build(
        ushort srcPort, ushort dstPort,
        uint seqNum, uint ackNum,
        TcpFlags flags, ushort windowSize,
        byte[]? payload = null,
        uint pseudoSum = 0)
    {
        payload ??= Array.Empty<byte>();
        var segment = new byte[HeaderLength + payload.Length];

        // Source Port
        segment[0] = (byte)(srcPort >> 8);
        segment[1] = (byte)srcPort;
        // Destination Port
        segment[2] = (byte)(dstPort >> 8);
        segment[3] = (byte)dstPort;
        // Sequence Number
        segment[4] = (byte)(seqNum >> 24);
        segment[5] = (byte)(seqNum >> 16);
        segment[6] = (byte)(seqNum >> 8);
        segment[7] = (byte)seqNum;
        // Acknowledgment Number
        segment[8] = (byte)(ackNum >> 24);
        segment[9] = (byte)(ackNum >> 16);
        segment[10] = (byte)(ackNum >> 8);
        segment[11] = (byte)ackNum;
        // Data Offset (5 = 20 bytes) + Reserved
        segment[12] = (byte)(5 << 4);
        // Flags
        segment[13] = (byte)flags;
        // Window Size
        segment[14] = (byte)(windowSize >> 8);
        segment[15] = (byte)windowSize;
        // Checksum (暂填 0)
        segment[16] = 0;
        segment[17] = 0;
        // Urgent Pointer
        segment[18] = 0;
        segment[19] = 0;
        // Payload
        if (payload.Length > 0)
            Array.Copy(payload, 0, segment, HeaderLength, payload.Length);

        // 计算校验和（含伪头部）
        if (pseudoSum != 0)
        {
            var segLen = (ushort)segment.Length;
            var sum = pseudoSum + segLen;
            var checksum = InternetChecksum.Compute(segment, sum);
            segment[16] = (byte)(checksum >> 8);
            segment[17] = (byte)checksum;
        }

        return segment;
    }

    /// <summary>原始数据缓冲区。</summary>
    public byte[] Buffer => _buffer;

    /// <summary>源端口。</summary>
    public ushort SourcePort => (ushort)((_buffer[0] << 8) | _buffer[1]);
    /// <summary>目标端口。</summary>
    public ushort DestinationPort => (ushort)((_buffer[2] << 8) | _buffer[3]);
    /// <summary>序列号。</summary>
    public uint SequenceNumber => (uint)(_buffer[4] << 24 | _buffer[5] << 16 | _buffer[6] << 8 | _buffer[7]);
    /// <summary>确认号。</summary>
    public uint AcknowledgmentNumber => (uint)(_buffer[8] << 24 | _buffer[9] << 16 | _buffer[10] << 8 | _buffer[11]);
    /// <summary>数据偏移（头部长度）。</summary>
    public int DataOffset => (_buffer[12] >> 4) * 4;
    /// <summary>TCP 标志位。</summary>
    public TcpFlags Flags => (TcpFlags)_buffer[13];
    /// <summary>窗口大小。</summary>
    public ushort WindowSize => (ushort)((_buffer[14] << 8) | _buffer[15]);
    /// <summary>紧急指针。</summary>
    public ushort UrgentPointer => (ushort)((_buffer[18] << 8) | _buffer[19]);

    /// <summary>
    /// TCP 负载数据（去掉头部后的内容）。
    /// </summary>
    public byte[] Payload
    {
        get
        {
            var payloadLen = _buffer.Length - _headerLen;
            if (payloadLen <= 0) return Array.Empty<byte>();
            var payload = new byte[payloadLen];
            Array.Copy(_buffer, _headerLen, payload, 0, payloadLen);
            return payload;
        }
    }

    public bool HasFlag(TcpFlags flag) => (_buffer[13] & (byte)flag) != 0;

    public override string ToString() =>
        $"TCP {SourcePort}->{DestinationPort} flags={Flags} seq={SequenceNumber} ack={AcknowledgmentNumber} len={_buffer.Length - _headerLen}";
}
