using System;

namespace FluentConnector.Atrust.Tcpip;

/// <summary>
/// RFC 1071 互联网校验和计算工具。
/// 用于计算 IPv4 头部校验和、TCP/UDP 伪头部校验和。
/// 参考 Go 源码 internal/zctcpip/tcpip.go。
/// </summary>
public static class InternetChecksum
{
    /// <summary>
    /// 计算 16 位 one's complement 校验和。
    /// </summary>
    public static ushort Compute(ReadOnlySpan<byte> data, uint initial = 0)
    {
        uint sum = initial;
        int i;
        for (i = 0; i + 1 < data.Length; i += 2)
        {
            sum += (uint)((data[i] << 8) | data[i + 1]);
        }
        if (i < data.Length)
        {
            sum += (uint)(data[i] << 8);
        }
        while ((sum >> 16) != 0)
        {
            sum = (sum & 0xFFFF) + (sum >> 16);
        }
        return (ushort)(~sum & 0xFFFF);
    }

    /// <summary>
    /// 计算 TCP/UDP 伪头部校验和的初始值。
    /// 伪头部 = 源IP(4B) + 目标IP(4B) + 0x00 + 协议 + 长度(2B)
    /// 参考 RFC 793。
    /// </summary>
    public static uint PseudoHeaderSum(byte[] srcIp, byte[] dstIp, byte protocol, ushort length)
    {
        uint sum = 0;
        // 源 IP（4 字节）
        sum += (uint)((srcIp[0] << 8) | srcIp[1]);
        sum += (uint)((srcIp[2] << 8) | srcIp[3]);
        // 目标 IP（4 字节）
        sum += (uint)((dstIp[0] << 8) | dstIp[1]);
        sum += (uint)((dstIp[2] << 8) | dstIp[3]);
        // 协议（1 字节）+ 零填充
        sum += (uint)(protocol << 8);
        // 传输层长度
        sum += length;
        return sum;
    }
}
