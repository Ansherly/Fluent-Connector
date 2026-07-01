using System;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// UDP 数据报构建/解析工具。
/// 参考 Go 源码 internal/zctcpip/udp.go。
/// </summary>
public class UdpPacket
{
    /// <summary>UDP 头部固定长度。</summary>
    public const int HeaderLength = 8;

    private readonly byte[] _buffer;

    private UdpPacket(byte[] buffer) => _buffer = buffer;

    public static UdpPacket FromBytes(byte[] data)
    {
        if (data.Length < HeaderLength)
            throw new ArgumentException($"UDP 数据报至少需要 {HeaderLength} 字节", nameof(data));
        return new UdpPacket(data);
    }

    /// <summary>
    /// 构建 UDP 数据报。
    /// </summary>
    public static byte[] Build(ushort srcPort, ushort dstPort, byte[] payload, uint pseudoSum = 0)
    {
        var datagram = new byte[HeaderLength + payload.Length];
        datagram[0] = (byte)(srcPort >> 8);
        datagram[1] = (byte)srcPort;
        datagram[2] = (byte)(dstPort >> 8);
        datagram[3] = (byte)dstPort;
        var len = (ushort)datagram.Length;
        datagram[4] = (byte)(len >> 8);
        datagram[5] = (byte)len;
        datagram[6] = 0; // Checksum high
        datagram[7] = 0; // Checksum low
        if (payload.Length > 0)
            Array.Copy(payload, 0, datagram, HeaderLength, payload.Length);

        if (pseudoSum != 0)
        {
            var sum = pseudoSum + len;
            var checksum = InternetChecksum.Compute(datagram, sum);
            datagram[6] = (byte)(checksum >> 8);
            datagram[7] = (byte)checksum;
        }

        return datagram;
    }

    /// <summary>原始数据缓冲区。</summary>
    public byte[] Buffer => _buffer;
    /// <summary>源端口。</summary>
    public ushort SourcePort => (ushort)((_buffer[0] << 8) | _buffer[1]);
    /// <summary>目标端口。</summary>
    public ushort DestinationPort => (ushort)((_buffer[2] << 8) | _buffer[3]);
    /// <summary>数据报长度。</summary>
    public ushort Length => (ushort)((_buffer[4] << 8) | _buffer[5]);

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
