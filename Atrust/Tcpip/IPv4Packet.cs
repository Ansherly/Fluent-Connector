using System;
using System.Net;
using System.Net.Sockets;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// IPv4 数据包构建/解析工具。
/// 封装标准 20 字节 IPv4 头部 + 负载的操作。
/// 参考 Go 源码 internal/zctcpip/ip.go。
/// </summary>
public class IPv4Packet
{
    /// <summary>IPv4 头部固定长度（无选项）。</summary>
    public const int HeaderLength = 20;

    private readonly byte[] _buffer;

    private IPv4Packet(byte[] buffer)
    {
        _buffer = buffer ?? throw new ArgumentNullException(nameof(buffer));
    }

    /// <summary>
    /// 从现有字节数组创建 IPv4 数据包（用于解析收到的包）。
    /// </summary>
    public static IPv4Packet FromBytes(byte[] data)
    {
        if (data.Length < HeaderLength)
            throw new ArgumentException($"IPv4 数据包至少需要 {HeaderLength} 字节", nameof(data));
        return new IPv4Packet(data);
    }

    /// <summary>
    /// 构建一个新的 IPv4 数据包。
    /// </summary>
    /// <param name="protocol">IP 协议号（6=TCP, 17=UDP）</param>
    /// <param name="srcIp">源 IP 地址</param>
    /// <param name="dstIp">目标 IP 地址</param>
    /// <param name="payload">负载数据</param>
    public static IPv4Packet Create(ProtocolType protocol, IPAddress srcIp, IPAddress dstIp, byte[]? payload = null)
    {
        payload ??= Array.Empty<byte>();
        var totalLen = HeaderLength + payload.Length;
        var buf = new byte[totalLen];

        // Version (4) + IHL (5)
        buf[0] = 0x45;
        // ToS
        buf[1] = 0;
        // Total Length
        buf[2] = (byte)(totalLen >> 8);
        buf[3] = (byte)totalLen;
        // Identification
        ushort id = (ushort)Random.Shared.Next();
        buf[4] = (byte)(id >> 8);
        buf[5] = (byte)id;
        // Flags (DF=1) + Fragment Offset
        buf[6] = 0x40;
        buf[7] = 0;
        // TTL
        buf[8] = 64;
        // Protocol
        buf[9] = (byte)protocol;
        // Header Checksum (暂填 0，下文计算)
        buf[10] = 0;
        buf[11] = 0;
        // Source IP
        var srcBytes = srcIp.GetAddressBytes();
        Array.Copy(srcBytes, 0, buf, 12, 4);
        // Destination IP
        var dstBytes = dstIp.GetAddressBytes();
        Array.Copy(dstBytes, 0, buf, 16, 4);
        // Payload
        if (payload.Length > 0)
            Array.Copy(payload, 0, buf, HeaderLength, payload.Length);

        var pkt = new IPv4Packet(buf);
        pkt.ResetChecksum();
        return pkt;
    }

    /// <summary>原始数据缓冲区。</summary>
    public byte[] Buffer => _buffer;

    /// <summary>IP 协议版本（应为 4）。</summary>
    public int Version => (_buffer[0] >> 4) & 0x0F;
    /// <summary>头部长度（单位 4 字节）。</summary>
    public int Ihl => _buffer[0] & 0x0F;
    /// <summary>服务类型。</summary>
    public byte Tos => _buffer[1];
    /// <summary>总长度（头部 + 负载）。</summary>
    public ushort TotalLength => (ushort)((_buffer[2] << 8) | _buffer[3]);
    /// <summary>数据包标识。</summary>
    public ushort Identification => (ushort)((_buffer[4] << 8) | _buffer[5]);
    /// <summary>标志位 + 分片偏移。</summary>
    public ushort FlagsFragmentOffset => (ushort)((_buffer[6] << 8) | _buffer[7]);
    /// <summary>生存时间。</summary>
    public byte Ttl => _buffer[8];
    /// <summary>协议号。</summary>
    public byte Protocol => _buffer[9];
    /// <summary>头部校验和。</summary>
    public ushort HeaderChecksum => (ushort)((_buffer[10] << 8) | _buffer[11]);
    /// <summary>源 IP 地址。</summary>
    public IPAddress SourceAddress => new(new[] { _buffer[12], _buffer[13], _buffer[14], _buffer[15] });
    /// <summary>目标 IP 地址。</summary>
    public IPAddress DestinationAddress => new(new[] { _buffer[16], _buffer[17], _buffer[18], _buffer[19] });

    /// <summary>
    /// 返回 IP 负载（去掉 IPv4 头部后的数据）。
    /// </summary>
    public byte[] Payload
    {
        get
        {
            var headerLen = Ihl * 4;
            if (headerLen > _buffer.Length)
                return Array.Empty<byte>();
            var payloadLen = _buffer.Length - headerLen;
            if (payloadLen <= 0)
                return Array.Empty<byte>();
            var payload = new byte[payloadLen];
            Array.Copy(_buffer, headerLen, payload, 0, payloadLen);
            return payload;
        }
    }

    /// <summary>
    /// 重新计算并写入头部校验和。
    /// </summary>
    public void ResetChecksum()
    {
        // 将校验和字段置零后计算
        _buffer[10] = 0;
        _buffer[11] = 0;
        var checksum = InternetChecksum.Compute(_buffer);
        _buffer[10] = (byte)(checksum >> 8);
        _buffer[11] = (byte)checksum;
    }

    /// <summary>
    /// 验证头部校验和是否正确。
    /// </summary>
    public bool IsValidChecksum
    {
        get
        {
            var existing = Checksum;
            // 将校验和字段置零后重新计算比对
            var saved10 = _buffer[10];
            var saved11 = _buffer[11];
            _buffer[10] = 0;
            _buffer[11] = 0;
            var computed = InternetChecksum.Compute(_buffer);
            _buffer[10] = saved10;
            _buffer[11] = saved11;
            return computed == existing;
        }
    }

    internal ushort Checksum => (ushort)((_buffer[10] << 8) | _buffer[11]);

    /// <summary>
    /// 计算 TCP/UDP 校验和所需的伪头部初始值（不含传输层长度）。
    /// 传输层长度由具体的 TCP/UDP 构建器在计算校验和时附加。
    /// </summary>
    public uint PseudoSum(byte protocol)
    {
        var srcBytes = SourceAddress.GetAddressBytes();
        var dstBytes = DestinationAddress.GetAddressBytes();
        return InternetChecksum.PseudoHeaderSum(srcBytes, dstBytes, protocol);
    }
}
