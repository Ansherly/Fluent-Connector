using System;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// ICMP 报文构建/解析工具。
/// 参考 Go 源码 internal/zctcpip/icmp.go。
/// </summary>
public class IcmpPacket
{
    /// <summary>ICMP 头部固定长度。</summary>
    public const int HeaderLength = 8;

    private readonly byte[] _buffer;

    private IcmpPacket(byte[] buffer) => _buffer = buffer;

    public static IcmpPacket FromBytes(byte[] data)
    {
        if (data.Length < HeaderLength)
            throw new ArgumentException($"ICMP 报文至少需要 {HeaderLength} 字节", nameof(data));
        return new IcmpPacket(data);
    }

    /// <summary>
    /// 构建 ICMP Echo Request 报文（ping）。
    /// </summary>
    public static byte[] BuildEchoRequest(ushort identifier, ushort sequenceNumber, byte[]? payload = null)
    {
        payload ??= Array.Empty<byte>();
        var packet = new byte[HeaderLength + payload.Length];
        packet[0] = 8; // Type: Echo Request
        packet[1] = 0; // Code
        packet[2] = 0; packet[3] = 0; // Checksum
        packet[4] = (byte)(identifier >> 8);
        packet[5] = (byte)identifier;
        packet[6] = (byte)(sequenceNumber >> 8);
        packet[7] = (byte)sequenceNumber;
        if (payload.Length > 0)
            Array.Copy(payload, 0, packet, HeaderLength, payload.Length);

        var checksum = InternetChecksum.Compute(packet);
        packet[2] = (byte)(checksum >> 8);
        packet[3] = (byte)checksum;
        return packet;
    }

    /// <summary>原始数据缓冲区。</summary>
    public byte[] Buffer => _buffer;

    /// <summary>ICMP 类型。</summary>
    public byte Type => _buffer[0];
    /// <summary>ICMP 代码。</summary>
    public byte Code => _buffer[1];

    /// <summary>负载数据。</summary>
    public byte[] Payload
    {
        get
        {
            if (_buffer.Length <= HeaderLength) return Array.Empty<byte>();
            var payload = new byte[_buffer.Length - HeaderLength];
            Array.Copy(_buffer, HeaderLength, payload, 0, payload.Length);
            return payload;
        }
    }
}
