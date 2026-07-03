using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using FluentConnector.Atrust.Logging;
using FluentConnector.Atrust.Tcpip;

namespace FluentConnector.Atrust.Tunnel;

/// <summary>
/// L3 隧道 TLS 连接。管理与 VPN 节点的一对一 TLS 连接，
/// 处理隧道认证、帧读写、心跳和虚拟 IP 分配。
/// 参考 Go 源码 client/atrust/l3tunnelconn.go。
/// </summary>
public class L3TunnelConnection : IDisposable
{
    private TcpClient? _tcpClient;
    private Stream? _stream;
    private readonly string _nodeAddress;
    private readonly string _sid;
    private readonly string _deviceId;
    private readonly string _signKeyHex;
    private readonly string _username;
    private readonly ConntrackManager _conntrackMgr;

    /// <summary>L3Tunnel 的合并 Channel Writer，收到数据时写入。</summary>
    private readonly ChannelWriter<byte[]> _packetWriter;

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private bool _disposed;

    /// <summary>隧道分配的虚拟 IP。</summary>
    public IPAddress? VirtualIP { get; private set; }

    /// <summary>隧道是否已连接。</summary>
    public bool IsConnected => _tcpClient?.Connected ?? false;

    /// <summary>连接跟踪管理器。</summary>
    public ConntrackManager ConntrackManager => _conntrackMgr;

    /// <summary>当虚拟 IP 分配/更新时触发。</summary>
    public event Action<IPAddress>? OnVirtualIpAssigned;

    /// <summary>当连接断开时触发。</summary>
    public event Action? OnDisconnected;

    public L3TunnelConnection(string nodeAddress, string sid, string deviceId,
        string signKeyHex, string username, ChannelWriter<byte[]> packetWriter)
    {
        _nodeAddress = nodeAddress;
        _sid = sid;
        _deviceId = deviceId;
        _signKeyHex = signKeyHex;
        _username = username;
        _packetWriter = packetWriter;
        _conntrackMgr = new ConntrackManager();
    }

    /// <summary>
    /// 建立 TLS 连接到 VPN 节点并完成隧道认证。
    /// </summary>
    public async Task ConnectAsync()
    {
        Logger.Info("Tunnel", $"正在连接 VPN 节点: {_nodeAddress}");

        var hostPort = _nodeAddress.Split(':');
        var host = hostPort[0];
        var port = hostPort.Length > 1 ? int.Parse(hostPort[1]) : 441;

        _tcpClient = new TcpClient();
        await _tcpClient.ConnectAsync(host, port);

        // 建立 TLS
        var sslStream = new SslStream(_tcpClient.GetStream(), false,
            (_, _, _, _) => true); // 跳过证书验证
        await sslStream.AuthenticateAsClientAsync(host);
        _stream = sslStream;

        Logger.Info("Tunnel", $"TLS 连接已建立: {host}:{port}");

        // 隧道认证（发送 SID）
        await AuthTunnelAsync();

        // 启动读取循环和心跳
        _ = ReadLoopAsync(_cts.Token);
        _ = HeartbeatLoopAsync(_cts.Token);

        Logger.Info("Tunnel", $"隧道认证完成，VIP: {VirtualIP}");
    }

    /// <summary>
    /// 隧道认证（发送 SID，接收 VIP）。
    /// 参考 Go 源码 authTunnel()。
    /// </summary>
    private async Task AuthTunnelAsync()
    {
        var authPacket = TunnelFrame.BuildTunnelAuthPacket(_sid);
        await WriteRawAsync(authPacket);

        // 读取方法响应: 0x05 0xD0
        var methodResp = new byte[2];
        await ReadFullAsync(methodResp);
        Logger.Debug("Tunnel", $"隧道认证方法响应: {methodResp[0]:X2} {methodResp[1]:X2}");

        if (methodResp[0] != 0x05 || methodResp[1] != 0xD0)
            throw new InvalidOperationException($"隧道认证方法响应异常: {methodResp[0]:X2} {methodResp[1]:X2}");

        // 读取认证响应: 0x53 <status> <len:2> <payload>
        var authHeader = new byte[4];
        await ReadFullAsync(authHeader);
        Logger.Debug("Tunnel", $"隧道认证头: {authHeader[0]:X2} {authHeader[1]:X2} {authHeader[2]:X2} {authHeader[3]:X2}");

        if (authHeader[0] != 0x53)
            throw new InvalidOperationException($"隧道认证版本异常: 0x{authHeader[0]:X2}");

        var status = authHeader[1];
        var payloadLen = (authHeader[2] << 8) | authHeader[3];

        if (payloadLen > 0)
        {
            var authPayload = new byte[payloadLen];
            await ReadFullAsync(authPayload);
            Logger.Debug("Tunnel", $"隧道认证负载: {Encoding.UTF8.GetString(authPayload)}");

            if (status != 0)
                throw new InvalidOperationException($"隧道认证失败: status={status}");

            // 解析认证响应
            using var doc = JsonDocument.Parse(authPayload);
            if (doc.RootElement.TryGetProperty("code", out var codeEl) && codeEl.GetInt64() != 0)
            {
                var msg = doc.RootElement.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : "";
                throw new InvalidOperationException($"隧道认证失败: code={codeEl.GetInt64()}, message={msg}");
            }
        }

        // 读取 VIP 数据头
        // VIP 头部: 0x05 <cmd> 0x00 <addrType>
        // 如果没有 VIP，可能没有任何数据
        // 参考 Go 源码 authTunnel() 中读取 VIP 头部的逻辑
        try
        {
            var vipHeader = new byte[4];
            var bytesRead = await _stream!.ReadAsync(vipHeader.AsMemory(0, 4)).AsTask();
            if (bytesRead < 4)
                return;

            Logger.Debug("Tunnel", $"VIP头部: {vipHeader[0]:X2} {vipHeader[1]:X2} {vipHeader[2]:X2} {vipHeader[3]:X2}");

            if (vipHeader[0] == 0x05)
            {
                var addrType = vipHeader[3];
                var dataLen = GetVipPayloadLength(addrType);
                if (dataLen > 0)
                {
                    var vipData = new byte[dataLen];
                    await ReadFullAsync(vipData);
                    Logger.Debug("Tunnel", $"VIP数据接收: {dataLen} 字节");

                    var ips = TunnelFrame.ParseVirtualIpData(vipData);
                    if (ips.Count > 0)
                    {
                        VirtualIP = ips[0];
                        Logger.Info("Tunnel", $"分配虚拟 IP: {VirtualIP}");
                        OnVirtualIpAssigned?.Invoke(VirtualIP);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Debug("Tunnel", $"VIP读取（可能无 VIP 数据）: {ex.Message}");
        }
    }

    /// <summary>
    /// 读取循环：持续从 TLS 连接读取帧，分发给对应的处理器。
    /// 参考 Go 源码 readLoop()。
    /// </summary>
    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _stream != null)
            {
                // 读取 2 字节头部
                var header = new byte[2];
                if (!await TryReadFullAsync(header, ct))
                    break;

                if (header[0] != 0x05) // 非标准帧，继续读取
                {
                    Logger.Debug("Tunnel", $"跳过非标准帧头: {header[0]:X2} {header[1]:X2}");
                    continue;
                }

                var cmd = header[1];

                if (cmd == TunnelFrame.CmdAuthResp || cmd == TunnelFrame.CmdSecondVipResp)
                {
                    // 认证/辅助VIP响应: <status><len:2><payload>
                    var statusLen = new byte[3];
                    if (!await TryReadFullAsync(statusLen, ct)) break;

                    var respStatus = statusLen[0];
                    var respPayloadLen = (statusLen[1] << 8) | statusLen[2];
                    var respPayload = new byte[respPayloadLen];
                    if (respPayloadLen > 0 && !await TryReadFullAsync(respPayload, ct)) break;

                    HandleAuthResponse(cmd, respStatus, respPayload);
                }
                else if (cmd == TunnelFrame.CmdDataResp)
                {
                    // 数据响应: 读 2 字节长度
                    var lenBytes = new byte[2];
                    if (!await TryReadFullAsync(lenBytes, ct)) break;

                    var payloadLen = (lenBytes[0] << 8) | lenBytes[1];

                    if (payloadLen > 0 && payloadLen <= TunnelFrame.MaxDataPayload)
                    {
                        // len 模式
                        var dataPayload = new byte[payloadLen];
                        if (!await TryReadFullAsync(dataPayload, ct)) break;
                        await _packetWriter.WriteAsync(dataPayload, ct);
                    }
                    else
                    {
                        // token 模式
                        await HandleTokenModeDataResponse(lenBytes, ct);
                    }
                }
                else if (cmd == TunnelFrame.CmdHeartbeatResp)
                {
                    Logger.Trace("Tunnel", "心跳响应");
                }
                else
                {
                    // 其他命令: 读取长度 + 负载
                    var lenBytes = new byte[2];
                    if (!await TryReadFullAsync(lenBytes, ct)) break;
                    var payloadLen = (lenBytes[0] << 8) | lenBytes[1];
                    if (payloadLen > 0)
                    {
                        var payload = new byte[payloadLen];
                        if (!await TryReadFullAsync(payload, ct)) break;
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warning("Tunnel", $"读取循环异常: {ex.Message}");
        }
        finally
        {
            Logger.Info("Tunnel", "隧道读取循环结束");
            OnDisconnected?.Invoke();
        }
    }

    /// <summary>
    /// 处理 token 模式的数据响应。
    /// </summary>
    private async Task HandleTokenModeDataResponse(byte[] firstTwoBytes, CancellationToken ct)
    {
        // 第一个字节是 tokenLen
        var tokenLen = firstTwoBytes[0];
        var buffer = new byte[1 + tokenLen]; // 重建完整数据
        buffer[0] = firstTwoBytes[0];

        if (tokenLen > 0)
        {
            var token = new byte[tokenLen];
            if (!await TryReadFullAsync(token, ct)) return;
            Array.Copy(token, 0, buffer, 1, tokenLen);
        }

        // 读取 reserved(2) + count(1)
        var extra = new byte[3];
        if (!await TryReadFullAsync(extra, ct)) return;

        var count = extra[2];
        // 构建完整 payload 用于 ParseDataPayload
        var payload = new byte[1 + tokenLen + 2 + 1 + count * 2]; // 近似
        // 简化处理：直接使用 ParseDataPayload 的格式
        payload[0] = (byte)tokenLen;
        if (tokenLen > 0) Array.Copy(buffer, 1, payload, 1, tokenLen);
        payload[1 + tokenLen] = extra[0];
        payload[2 + tokenLen] = extra[1];
        payload[3 + tokenLen] = extra[2];

        // 读取每个包
        var packets = new System.Collections.Generic.List<byte[]>();
        for (int i = 0; i < count; i++)
        {
            var lenBytes = new byte[2];
            if (!await TryReadFullAsync(lenBytes, ct)) return;
            var plen = (lenBytes[0] << 8) | lenBytes[1];
            if (plen == 0) continue;
            var pkt = new byte[plen];
            if (!await TryReadFullAsync(pkt, ct)) return;
            packets.Add(pkt);
            await _packetWriter.WriteAsync(pkt, ct);
        }
    }

    /// <summary>
    /// 心跳循环（25 秒间隔）。
    /// 参考 Go 源码 heartbeatLoop()。
    /// </summary>
    private async Task HeartbeatLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(25000, ct);
                var hb = TunnelFrame.BuildHeartbeatFrame();
                WriteRaw(hb);
                Logger.Trace("Tunnel", "发送心跳");
            }
            catch { break; }
        }
    }

    /// <summary>
    /// 处理认证响应帧。
    /// </summary>
    private void HandleAuthResponse(byte cmd, byte status, byte[] payload)
    {
        if (cmd == TunnelFrame.CmdAuthResp)
        {
            if (status != 0)
            {
                Logger.Warning("Tunnel", $"认证响应: status={status}");
                // 尝试解析 payload 中的 conntrackHash，标记认证失败
                try
                {
                    using var doc = JsonDocument.Parse(payload);
                    ulong conntrackHash = 0;
                    if (doc.RootElement.TryGetProperty("data", out var data))
                    {
                        if (data.TryGetProperty("conntrackHash", out var hashEl))
                            conntrackHash = hashEl.GetUInt64();
                    }
                    else if (doc.RootElement.TryGetProperty("conntrackHash", out var hashEl2))
                    {
                        conntrackHash = hashEl2.GetUInt64();
                    }

                    if (conntrackHash > 0)
                    {
                        _conntrackMgr.MarkAuth(conntrackHash, "", $"认证失败: status={status}");
                        Logger.Debug("Tunnel", $"已标记认证失败: conntrackHash={conntrackHash}");
                    }
                }
                catch { }
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(payload);

                // 解析 conntrackHash 和 connectToken
                ulong conntrackHash = 0;
                string? token = null;

                if (doc.RootElement.TryGetProperty("data", out var data))
                {
                    if (data.TryGetProperty("conntrackHash", out var hashEl))
                        conntrackHash = hashEl.GetUInt64();
                    if (data.TryGetProperty("connectToken", out var tokenEl))
                        token = tokenEl.GetString();
                    if (token == null && data.TryGetProperty("token", out var tokenEl2))
                        token = tokenEl2.GetString();

                    if (conntrackHash > 0)
                    {
                        _conntrackMgr.MarkAuth(conntrackHash, token ?? "");
                        Logger.Debug("Tunnel", $"认证成功: conntrackHash={conntrackHash}, token={token?[..Math.Min(8, token?.Length ?? 0)]}...");
                    }
                }
            }
            catch (JsonException ex)
            {
                Logger.Warning("Tunnel", $"解析认证响应失败: {ex.Message}");
            }
        }
        else if (cmd == TunnelFrame.CmdSecondVipResp)
        {
            Logger.Debug("Tunnel", "辅助 VIP 响应已接收");
        }
    }

    /// <summary>
    /// 从隧道读取一个 IP 数据包（阻塞）。
    /// 已废弃：数据现在通过 ChannelWriter 直接写入 L3Tunnel 的合并 Channel。
    /// </summary>
    [Obsolete("Use L3Tunnel.ReadPacketAsync instead")]
    public async Task<byte[]> ReadPacketAsync(CancellationToken ct = default)
    {
        // 此方法不再使用，数据直接写入 L3Tunnel._mergedPackets
        await Task.Yield();
        throw new NotSupportedException("Use L3Tunnel.ReadPacketAsync");
    }

    /// <summary>
    /// 写入一个 IP 数据包到隧道。
    /// 参考 Go 源码 WritePacket()。
    /// </summary>
    public async Task WritePacketAsync(PacketMeta meta, string appId, string nodeGroupId, byte[] ipPacket, CancellationToken ct = default)
    {
        var conntrackKey = meta.ConntrackKey;
        var ctEntry = _conntrackMgr.GetOrCreate(conntrackKey, appId, nodeGroupId);

        // 确保认证已完成
        if (!ctEntry.IsAuthenticated)
        {
            Logger.Debug("Tunnel", $"Conntrack 认证: conntrackKey={conntrackKey}");
            // 发起认证请求
            var authPayload = TunnelAuth.BuildAuthRequest(_sid, _signKeyHex, _deviceId,
                _username, meta, ctEntry);
            var authFrame = TunnelFrame.BuildAuthFrame(authPayload);
            await WriteRawAsync(authFrame);
            Logger.Trace("Tunnel", $"认证请求已发送, 等待响应...");

            // 等待认证完成
            var success = await ctEntry.WaitForAuthAsync();
            if (!success)
                throw new InvalidOperationException($"连接认证失败: {ctEntry.AuthError}");
            Logger.Debug("Tunnel", $"Conntrack 认证成功: conntrackKey={conntrackKey}, token={ctEntry.ConnectToken?[..Math.Min(8, ctEntry.ConnectToken?.Length ?? 0)]}...");
        }

        var token = ctEntry.ConnectToken;
        if (string.IsNullOrEmpty(token))
            throw new InvalidOperationException("缺少连接令牌");

        var dataPayload = TunnelFrame.BuildDataPayload(token, new[] { ipPacket });
        await WriteRawAsync(dataPayload);
        Logger.Trace("Tunnel", $"数据包已写入隧道: {ipPacket.Length} 字节, token={token[..Math.Min(8, token.Length)]}..., 目标={meta}");
    }

    /// <summary>
    /// 同步写入原始字节到 TLS 流（仅心跳等非关键路径使用）。
    /// </summary>
    private void WriteRaw(byte[] data)
    {
        if (_stream == null) return;
        _writeLock.Wait();
        try
        {
            _stream.Write(data, 0, data.Length);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// 异步写入原始字节到 TLS 流。
    /// </summary>
    private async Task WriteRawAsync(byte[] data)
    {
        if (_stream == null) return;
        await _writeLock.WaitAsync();
        try
        {
            await _stream.WriteAsync(data, 0, data.Length);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// 从流中读取指定数量的字节。
    /// </summary>
    private async Task ReadFullAsync(byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream!.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset));
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    /// <summary>
    /// 尝试从流中读取指定数量的字节，失败返回 false。
    /// </summary>
    private async Task<bool> TryReadFullAsync(byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream!.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    private static int GetVipPayloadLength(byte addrType)
    {
        return addrType switch
        {
            1 => 6,    // IPv4
            4 => 18,   // IPv6
            5 => 22,   // Dual stack
            _ => 4
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _cts.Dispose();
        _stream?.Dispose();
        _tcpClient?.Dispose();
        _writeLock.Dispose();
        _conntrackMgr.Clear();
    }
}
