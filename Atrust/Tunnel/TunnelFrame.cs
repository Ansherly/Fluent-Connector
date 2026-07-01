using System;
using System.Collections.Generic;
using System.Net;

namespace FluentConnector.Atrust.Tunnel;

/// <summary>
/// L3 隧道二进制帧协议工具。
/// 负责构建/解析认证帧、数据帧、心跳帧等。
/// 参考 Go 源码 client/atrust/l3tunnelconn.go。
/// </summary>
public static class TunnelFrame
{
    /// <summary>协议版本。</summary>
    public const byte Version = 0x05;

    /// <summary>连接流认证请求。</summary>
    public const byte CmdAuthReq = 0x13;
    /// <summary>连接流认证响应。</summary>
    public const byte CmdAuthResp = 0x93;
    /// <summary>数据请求。</summary>
    public const byte CmdDataReq = 0x14;
    /// <summary>数据响应。</summary>
    public const byte CmdDataResp = 0x94;
    /// <summary>心跳请求。</summary>
    public const byte CmdHeartbeatReq = 0x15;
    /// <summary>心跳响应。</summary>
    public const byte CmdHeartbeatResp = 0x95;
    /// <summary>辅助 VIP 请求。</summary>
    public const byte CmdSecondVipReq = 0x16;
    /// <summary>辅助 VIP 响应。</summary>
    public const byte CmdSecondVipResp = 0x96;

    /// <summary>数据负载的最大长度，超过此值使用 token 模式。</summary>
    public const int MaxDataPayload = 4096;

    /// <summary>
    /// 构建隧道 SID 认证数据包（authTunnel 阶段）。
    /// </summary>
    public static byte[] BuildTunnelAuthPacket(string sid)
    {
        var jsonPayload = System.Text.Json.JsonSerializer.Serialize(new { sid });
        var payloadBytes = System.Text.Encoding.UTF8.GetBytes(jsonPayload);

        // 0x53 0x00 <len:2> <payload>
        var header = new byte[4 + payloadBytes.Length];
        header[0] = 0x53;
        header[1] = 0x00;
        header[2] = (byte)(payloadBytes.Length >> 8);
        header[3] = (byte)payloadBytes.Length;
        Array.Copy(payloadBytes, 0, header, 4, payloadBytes.Length);

        // 组装: 0x05 0x01 0xD0 + header + 0x05 0x04 0x00 0x01 0x00 0x00 0x00 0x00 0x00 0x00
        var packet = new byte[3 + header.Length + 10];
        packet[0] = Version;
        packet[1] = 0x01;
        packet[2] = 0xD0;
        Array.Copy(header, 0, packet, 3, header.Length);
        packet[3 + header.Length] = 0x05;
        packet[4 + header.Length] = 0x04;
        packet[5 + header.Length] = 0x00;
        packet[6 + header.Length] = 0x01;
        packet[7 + header.Length] = 0x00;
        packet[8 + header.Length] = 0x00;
        packet[9 + header.Length] = 0x00;
        packet[10 + header.Length] = 0x00;
        packet[11 + header.Length] = 0x00;
        packet[12 + header.Length] = 0x00;

        return packet;
    }

    /// <summary>
    /// 构建认证请求帧 (0x13)。
    /// </summary>
    public static byte[] BuildAuthFrame(byte[] jsonPayload)
    {
        var frame = new byte[4 + jsonPayload.Length];
        frame[0] = Version;
        frame[1] = CmdAuthReq;
        frame[2] = (byte)(jsonPayload.Length >> 8);
        frame[3] = (byte)jsonPayload.Length;
        Array.Copy(jsonPayload, 0, frame, 4, jsonPayload.Length);
        return frame;
    }

    /// <summary>
    /// 构建心跳帧 (0x15 0x00 0x00)。
    /// </summary>
    public static byte[] BuildHeartbeatFrame()
    {
        return new byte[] { Version, CmdHeartbeatReq, 0x00, 0x00 };
    }

    /// <summary>
    /// 构建数据负载（含 token 和 IP 数据包）。
    /// </summary>
    public static byte[] BuildDataPayload(string token, byte[][] packets)
    {
        var tokenBytes = System.Text.Encoding.UTF8.GetBytes(token);
        var payloadLen = 1 + tokenBytes.Length + 2 + 1; // tokenLen + token + reserved(2) + count
        foreach (var pkt in packets)
        {
            payloadLen += 2 + pkt.Length;
        }

        var payload = new byte[2 + payloadLen];
        payload[0] = Version;
        payload[1] = CmdDataReq;

        int offset = 2;
        payload[offset++] = (byte)tokenBytes.Length;
        Array.Copy(tokenBytes, 0, payload, offset, tokenBytes.Length);
        offset += tokenBytes.Length;
        payload[offset++] = 0x00; // reserved
        payload[offset++] = 0x00; // reserved
        payload[offset++] = (byte)packets.Length; // count

        foreach (var pkt in packets)
        {
            payload[offset++] = (byte)(pkt.Length >> 8);
            payload[offset++] = (byte)pkt.Length;
            Array.Copy(pkt, 0, payload, offset, pkt.Length);
            offset += pkt.Length;
        }

        return payload;
    }

    /// <summary>
    /// 解析数据帧中的 IP 数据包列表。
    /// </summary>
    public static List<byte[]> ParseDataPayload(byte[] payload)
    {
        var packets = new List<byte[]>();
        if (payload.Length < 4) return packets;

        int idx = 0;
        byte tokenLen = payload[idx++];
        idx += tokenLen; // 跳过 token
        if (idx + 2 > payload.Length) return packets;
        idx += 2; // 跳过 reserved
        if (idx >= payload.Length) return packets;
        byte count = payload[idx++];

        for (int i = 0; i < count; i++)
        {
            if (idx + 2 > payload.Length) break;
            var plen = (payload[idx] << 8) | payload[idx + 1];
            idx += 2;
            if (idx + plen > payload.Length) break;
            var pkt = new byte[plen];
            Array.Copy(payload, idx, pkt, 0, plen);
            idx += plen;
            packets.Add(pkt);
        }

        return packets;
    }

    /// <summary>
    /// 解析 VIP 数据中的 IP 地址列表。
    /// 参考 Go 源码 parseVirtualIPData()。
    /// </summary>
    public static List<IPAddress> ParseVirtualIpData(byte[] data)
    {
        var ips = new List<IPAddress>();
        if (data == null) return ips;

        switch (data.Length)
        {
            case 6: // IPv4
                ips.Add(new IPAddress(new[] { data[0], data[1], data[2], data[3] }));
                break;
            case 18: // IPv6
                var ipv6 = new byte[16];
                Array.Copy(data, 0, ipv6, 0, 16);
                ips.Add(new IPAddress(ipv6));
                break;
            case 22: // Dual stack (IPv4 + IPv6)
                ips.Add(new IPAddress(new[] { data[0], data[1], data[2], data[3] }));
                var ipv62 = new byte[16];
                Array.Copy(data, 4, ipv62, 0, 16);
                ips.Add(new IPAddress(ipv62));
                break;
        }

        return ips;
    }

    /// <summary>
    /// 解析服务端数据响应，区分 len 模式和 token 模式。
    /// 参考 Go 源码 readDataRespPayload()。
    /// </summary>
    public static (byte[] RawPayload, string Mode, List<byte[]> Packets) ParseDataResponse(byte[] header, byte[] additionalData)
    {
        // len 模式: <len:2> <payload>
        if (additionalData.Length >= 2)
        {
            var payloadLen = (additionalData[0] << 8) | additionalData[1];
            if (payloadLen > 0 && payloadLen <= MaxDataPayload && additionalData.Length >= 2 + payloadLen)
            {
                var rawPayload = new byte[payloadLen];
                Array.Copy(additionalData, 2, rawPayload, 0, payloadLen);
                return (rawPayload, "len", new List<byte[]> { rawPayload });
            }
        }

        // token 模式: 由上级解析
        return (additionalData, "token", ParseDataPayload(additionalData));
    }

    /// <summary>
    /// 判断帧是否为数据响应帧。
    /// </summary>
    public static bool IsDataResponse(byte cmd) => cmd == CmdDataResp;

    /// <summary>
    /// 判断帧是否为认证响应帧。
    /// </summary>
    public static bool IsAuthResponse(byte cmd) => cmd == CmdAuthResp;

    /// <summary>
    /// 判断帧是否为心跳响应帧。
    /// </summary>
    public static bool IsHeartbeatResponse(byte cmd) => cmd == CmdHeartbeatResp;
}
