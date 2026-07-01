using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FluentConnector.Atrust.Logging;

namespace FluentConnector.Atrust.Proxy;

/// <summary>
/// HTTP CONNECT 代理服务器。监听本地端口，接受 HTTP CONNECT 请求，
/// 通过 L3 隧道转发 TCP 流量。
/// 参考 Go 源码 service/http.go。
/// </summary>
public class HttpProxyServer : IDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private bool _running;

    /// <summary>监听的本地端口。</summary>
    public int Port { get; }
    /// <summary>是否正在运行。</summary>
    public bool IsRunning => _running;

    /// <summary>
    /// TCP 连接转发回调：目标IP, 目标端口, 浏览器TcpClient, 取消令牌。
    /// HTTP CONNECT 握手完成后调用此回调进行数据中继。
    /// </summary>
    public Func<IPAddress, ushort, TcpClient, CancellationToken, Task>? OnTcpForwardRequested { get; set; }

    /// <summary>
    /// 自定义 DNS 解析器（可选）。设置后，域名解析优先使用此回调，
    /// 可返回 VPN 内部 IP（如 10.10.98.98）代替系统 DNS 结果。
    /// </summary>
    public Func<string, Task<IPAddress>>? DnsMapper { get; set; }

    public HttpProxyServer(int port)
    {
        Port = port;
    }

    /// <summary>
    /// 启动 HTTP 代理服务器。
    /// </summary>
    public Task StartAsync()
    {
        if (_running) return Task.CompletedTask;

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Loopback, Port);
        _listener.Start(128);
        _running = true;

        Logger.Info("Proxy", $"HTTP 代理启动: 127.0.0.1:{Port}");
        _ = AcceptLoopAsync(_cts.Token);
        return Task.CompletedTask;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await _listener!.AcceptTcpClientAsync();
                _ = HandleConnectionAsync(client, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            Logger.Error("Proxy", $"HTTP 代理接受循环异常: {ex.Message}");
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken ct)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();

                // 读取 HTTP CONNECT 请求
                var buffer = new byte[4096];
                var bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (bytesRead == 0) return;

                var request = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                var lines = request.Split('\r', '\n');
                if (lines.Length == 0) return;

                var firstLine = lines[0].Trim();
                Logger.Debug("Proxy", $"HTTP 代理请求: {firstLine}");

                // 解析 CONNECT host:port
                if (firstLine.StartsWith("CONNECT ", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = firstLine.Split(' ');
                    if (parts.Length >= 2)
                    {
                        var hostPort = parts[1].Split(':');
                        if (hostPort.Length == 2 && ushort.TryParse(hostPort[1], out var port))
                        {
                            var host = hostPort[0];

                            // DNS 解析
                            try
                            {
                                IPAddress destIp;
                                if (DnsMapper != null)
                                {
                                    destIp = await DnsMapper(host);
                                }
                                else
                                {
                                    var addresses = await Dns.GetHostAddressesAsync(host);
                                    if (addresses.Length == 0) return;
                                    destIp = addresses[0];
                                }

                                // 回复 200 Connection Established
                                var response = "HTTP/1.1 200 Connection Established\r\n\r\n";
                                var responseBytes = Encoding.ASCII.GetBytes(response);
                                await stream.WriteAsync(responseBytes, 0, responseBytes.Length);

                                // 启动隧道转发
                                if (OnTcpForwardRequested != null)
                                    await OnTcpForwardRequested(destIp, (ushort)port, client, ct);
                            }
                            catch
                            {
                                var response = "HTTP/1.1 502 Bad Gateway\r\n\r\n";
                                var responseBytes = Encoding.ASCII.GetBytes(response);
                                await stream.WriteAsync(responseBytes, 0, responseBytes.Length);
                            }
                        }
                    }
                }
                // 非 CONNECT 请求暂不支持
                else
                {
                    var response = "HTTP/1.1 405 Method Not Allowed\r\n\r\n";
                    var responseBytes = Encoding.ASCII.GetBytes(response);
                    await stream.WriteAsync(responseBytes, 0, responseBytes.Length);
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Debug("Proxy", $"HTTP 代理处理异常: {ex.Message}");
        }
    }

    public void Stop()
    {
        _running = false;
        _cts?.Cancel();
        _listener?.Stop();
        Logger.Info("Proxy", "HTTP 代理已停止");
    }

    public void Dispose()
    {
        Stop();
        _cts?.Dispose();
    }
}
