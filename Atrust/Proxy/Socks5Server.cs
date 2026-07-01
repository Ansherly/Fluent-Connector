using System;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FluentConnector.Atrust.Logging;
using FluentConnector.Atrust.Tcpip;
using FluentConnector.Atrust.Tunnel;

namespace FluentConnector.Atrust.Proxy;

/// <summary>
/// SOCKS5 代理服务器。监听本地端口，接受 SOCKS5 CONNECT 请求，
/// 通过 L3 隧道转发 TCP 流量。
/// 参考 Go 源码 service/socks.go。
/// </summary>
public class Socks5Server : IDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private bool _running;

    /// <summary>监听的本地端口。</summary>
    public int Port { get; }

    /// <summary>是否正在运行。</summary>
    public bool IsRunning => _running;

    /// <summary>
    /// 当有数据需要发送到隧道时触发。参数为 (PacketMeta, byte[] ipPacket)。
    /// </summary>
    public event Action<PacketMeta, byte[]>? OnPacketToTunnel;

    /// <summary>
    /// TCP 连接转发回调：目标IP, 目标端口, 浏览器TcpClient, 取消令牌。
    /// SOCKS5 握手完成后调用此回调进行数据中继。
    /// </summary>
    public Func<IPAddress, ushort, TcpClient, CancellationToken, Task>? OnTcpForwardRequested { get; set; }

    /// <summary>
    /// 自定义 DNS 解析器（可选）。设置后，域名解析优先使用此回调，
    /// 可返回 VPN 内部 IP（如 10.10.98.98）代替系统 DNS 结果。
    /// </summary>
    public Func<string, Task<IPAddress>>? DnsMapper { get; set; }

    /// <summary>
    /// 创建 SOCKS5 代理服务器。
    /// </summary>
    public Socks5Server(int port)
    {
        Port = port;
    }

    /// <summary>
    /// 启动 SOCKS5 代理服务器。
    /// </summary>
    public Task StartAsync()
    {
        if (_running) return Task.CompletedTask;

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, Port);
        _listener.Start(128);
        _running = true;

        Logger.Info("Proxy", $"SOCKS5 代理启动: 127.0.0.1:{Port}");
        _ = AcceptLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    /// <summary>
    /// TCP 接受循环。
    /// </summary>
    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await _listener!.AcceptTcpClientAsync();
                Logger.Debug("Proxy", $"SOCKS5 新连接: {client.Client.RemoteEndPoint}");

                // 每个连接一个独立任务处理
                _ = HandleConnectionAsync(client, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            Logger.Error("Proxy", $"SOCKS5 接受循环异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 处理单个 SOCKS5 连接。
    /// </summary>
    private async Task HandleConnectionAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();

                // Step 1: 读取 SOCKS5 问候
                // 格式: [version, nmethods, methods...]
                var greeting = new byte[2];
                if (await ReadExactAsync(stream, greeting) < 2) return;

                var nmethods = greeting[1];
                var methods = new byte[nmethods];
                if (nmethods > 0)
                    await ReadExactAsync(stream, methods);

                // 响应：无认证
                stream.WriteByte(0x05); // SOCKS5
                stream.WriteByte(0x00); // NO AUTH

                // Step 2: 读取 SOCKS5 请求
                // 格式: [ver, cmd, rsv, atyp, dst...]
                var requestHeader = new byte[4];
                if (await ReadExactAsync(stream, requestHeader) < 4) return;

                var cmd = requestHeader[1]; // 0x01 = CONNECT
                var atyp = requestHeader[3];

                if (cmd != 0x01)
                {
                    // 不支持的命令
                    stream.WriteByte(0x05);
                    stream.WriteByte(0x07); // Command not supported
                    stream.WriteByte(0x00);
                    stream.WriteByte(0x01);
                    stream.Write(new byte[4]);
                    stream.Write(new byte[2]);
                    return;
                }

                // 解析目标地址和端口
                IPAddress? destIp = null;
                ushort destPort;

                if (atyp == 0x01) // IPv4
                {
                    var addrBytes = new byte[4];
                    await ReadExactAsync(stream, addrBytes);
                    destIp = new IPAddress(addrBytes);

                    var portBytes = new byte[2];
                    await ReadExactAsync(stream, portBytes);
                    destPort = (ushort)((portBytes[0] << 8) | portBytes[1]);

                    // 回复 SOCKS5 成功响应（先回复再转发）
                    SendSocks5Success(stream);

                    // 启动隧道转发
                    if (OnTcpForwardRequested != null)
                        await OnTcpForwardRequested(destIp, destPort, client, ct);
                }
                else if (atyp == 0x03) // 域名
                {
                    var domainLen = stream.ReadByte();
                    if (domainLen <= 0) return;
                    var domainBytes = new byte[domainLen];
                    await ReadExactAsync(stream, domainBytes);
                    var destHost = System.Text.Encoding.ASCII.GetString(domainBytes);

                    var portBytes = new byte[2];
                    await ReadExactAsync(stream, portBytes);
                    destPort = (ushort)((portBytes[0] << 8) | portBytes[1]);

                    // DNS 解析
                    try
                    {
                        if (DnsMapper != null)
                        {
                            destIp = await DnsMapper(destHost);
                        }
                        else
                        {
                            var addresses = await System.Net.Dns.GetHostAddressesAsync(destHost);
                            if (addresses.Length == 0) return;
                            destIp = addresses[0];
                        }

                        // 回复 SOCKS5 成功响应（先回复再转发）
                        SendSocks5Success(stream);

                        // 启动隧道转发
                        if (OnTcpForwardRequested != null)
                            await OnTcpForwardRequested(destIp, destPort, client, ct);
                    }
                    catch
                    {
                        // 域名解析失败
                        stream.WriteByte(0x05);
                        stream.WriteByte(0x04); // Host unreachable
                        stream.WriteByte(0x00);
                        stream.WriteByte(0x01);
                        stream.Write(new byte[4]);
                        stream.Write(new byte[2]);
                        return;
                    }
                }
                else
                {
                    // 不支持的地址类型
                    stream.WriteByte(0x05);
                    stream.WriteByte(0x08); // Address type not supported
                    stream.WriteByte(0x00);
                    stream.WriteByte(0x01);
                    stream.Write(new byte[4]);
                    stream.Write(new byte[2]);
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Debug("Proxy", $"SOCKS5 连接处理异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 发送 SOCKS5 成功响应（IPv4 类型）。
    /// </summary>
    private static void SendSocks5Success(NetworkStream stream)
    {
        stream.WriteByte(0x05); // SOCKS5
        stream.WriteByte(0x00); // Success
        stream.WriteByte(0x00); // Reserved
        stream.WriteByte(0x01); // IPv4
        stream.Write(IPAddress.Loopback.GetAddressBytes());
        stream.Write(new byte[] { 0x00, 0x00 }); // Bound port
    }

    private static async Task<int> ReadExactAsync(NetworkStream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer, offset, buffer.Length - offset);
            if (read == 0) return offset;
            offset += read;
        }
        return offset;
    }

    /// <summary>
    /// 停止 SOCKS5 代理服务器。
    /// </summary>
    public void Stop()
    {
        _running = false;
        _cts?.Cancel();
        _listener?.Stop();
        Logger.Info("Proxy", "SOCKS5 代理已停止");
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}
