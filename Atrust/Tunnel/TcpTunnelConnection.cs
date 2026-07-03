using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using FluentConnector.Atrust.Auth;
using FluentConnector.Atrust.Logging;

namespace FluentConnector.Atrust.Tunnel;

// JSON 模型，用于 TCP 隧道认证中的 env 字段
public class TrustEnvJson
{
    [JsonPropertyName("application")]
    public ApplicationJson Application { get; set; } = new();
}

public class ApplicationJson
{
    [JsonPropertyName("runtime")]
    public RuntimeJson Runtime { get; set; } = new();
}

public class RuntimeJson
{
    [JsonPropertyName("process")]
    public ProcessJson Process { get; set; } = new();

    [JsonPropertyName("process_trusted")]
    public string ProcessTrusted { get; set; } = "TRUSTED";
}

public class ProcessJson
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("digital_signature")]
    public string DigitalSignature { get; set; } = "";

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = "";

    [JsonPropertyName("fingerprint")]
    public string Fingerprint { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("security_env")]
    public string SecurityEnv { get; set; } = "normal";
}

/// <summary>
/// TCP Tunnel 连接。为每条代理 TCP 连接创建独立的 TLS 连接到最佳节点，
/// 通过 TCP Tunnel 协议握手后直接中继原始 TCP 字节流。
/// 参考 Go 源码 client/atrust/tcptunnel.go 的 DialTCP() + tcpTunnelConn。
/// </summary>
public class TcpTunnelConnection : IDisposable
{
    private TcpClient? _tcpClient;
    private Stream? _stream;
    private readonly string _nodeAddress;
    private readonly IPAddress _destIp;
    private readonly ushort _destPort;
    private readonly string _destAddr;
    private readonly string _appId;
    private readonly string _sid;
    private readonly string _deviceId;
    private readonly string _signKeyHex;
    private readonly string _username;
    private readonly string _connectionId;
    private bool _disposed;

    /// <summary>
    /// 创建 TCP Tunnel 连接。
    /// </summary>
    public TcpTunnelConnection(
        string nodeAddress,
        IPAddress destIp,
        ushort destPort,
        string appId,
        string sid,
        string deviceId,
        string signKeyHex,
        string username)
    {
        _nodeAddress = nodeAddress;
        _destIp = destIp;
        _destPort = destPort;
        _destAddr = $"{destIp}:{destPort}";
        _appId = appId;
        _sid = sid;
        _deviceId = deviceId;
        _signKeyHex = signKeyHex;
        _username = username;
        _connectionId = BuildConnectionId(deviceId);
    }

    /// <summary>
    /// 建立 TCP Tunnel：TLS 连接 → 发送 init + dest → 验证协议响应。
    /// </summary>
    public async Task ConnectAsync(CancellationToken ct = default)
    {
        var hostPort = _nodeAddress.Split(':');
        var host = hostPort[0];
        var port = hostPort.Length > 1 ? int.Parse(hostPort[1]) : 441;

        _tcpClient = new TcpClient();
        await _tcpClient.ConnectAsync(host, port, ct);

        var sslStream = new SslStream(_tcpClient.GetStream(), false,
            (_, _, _, _) => true);
        await sslStream.AuthenticateAsClientAsync(host);
        _stream = sslStream;

        Logger.Debug("TcpTunnel", $"TCP Tunnel TLS 已建立: {host}:{port}");

        // 1. 发送 init 帧
        var initFrame = BuildInitFrame();
        await _stream.WriteAsync(initFrame, 0, initFrame.Length, ct);
        Logger.Debug("TcpTunnel", $"已发送 init: {initFrame.Length} 字节");

        // 2. 发送 dest 帧
        var destFrame = BuildDestFrame();
        await _stream.WriteAsync(destFrame, 0, destFrame.Length, ct);
        Logger.Debug("TcpTunnel", $"已发送 dest: {BitConverter.ToString(destFrame)}");

        // 3. 读取协议响应
        await ReadProtocolResponse(ct);

        Logger.Info("TcpTunnel", $"TCP Tunnel 已建立 -> {_destAddr}");
    }

    /// <summary>
    /// 从隧道读取数据。返回 null 表示连接关闭。
    /// </summary>
    public async Task<byte[]?> ReadAsync(CancellationToken ct = default)
    {
        if (_stream == null) return null;

        while (!ct.IsCancellationRequested)
        {
            var header = new byte[2];
            if (!await TryReadFullAsync(header, ct))
                return null;

            if (header[0] == 0x01 && header[1] == 0x00)
            {
                // 数据帧
                var lenBytes = new byte[2];
                if (!await TryReadFullAsync(lenBytes, ct))
                    return null;
                var length = (lenBytes[0] << 8) | lenBytes[1];
                if (length == 0) continue;

                var data = new byte[length];
                if (!await TryReadFullAsync(data, ct))
                    return null;
                return data;
            }

            if (header[0] == 0x01 && header[1] == 0x01)
            {
                // 关闭帧
                var closeBytes = new byte[2];
                if (!await TryReadFullAsync(closeBytes, ct))
                    return null;
                if (closeBytes[0] == 0x30 && closeBytes[1] == 0x30)
                {
                    Logger.Debug("TcpTunnel", "服务端关闭连接");
                }
                return null; // 连接已关闭
            }

            if (header[0] == 0x53 && header[1] == 0x00)
            {
                // 协议响应（可能在数据阶段收到）
                var lenBytes = new byte[2];
                if (!await TryReadFullAsync(lenBytes, ct))
                    return null;
                var length = (lenBytes[0] << 8) | lenBytes[1];
                if (length > 0)
                {
                    var skipBuf = new byte[length];
                    if (!await TryReadFullAsync(skipBuf, ct))
                        return null;
                }
                Logger.Debug("TcpTunnel", "数据阶段收到协议响应，已跳过");
                continue;
            }

            // 未知帧
            Logger.Debug("TcpTunnel", $"收到未知头部: 0x{header[0]:X2} 0x{header[1]:X2}");
        }

        return null;
    }

    /// <summary>
    /// 向隧道写入数据。
    /// </summary>
    public async Task WriteAsync(byte[] data, CancellationToken ct = default)
    {
        if (_stream == null) return;

        var frame = new byte[4 + data.Length];
        frame[0] = 0x01;
        frame[1] = 0x00;
        frame[2] = (byte)(data.Length >> 8);
        frame[3] = (byte)data.Length;
        Array.Copy(data, 0, frame, 4, data.Length);

        await _stream.WriteAsync(frame, 0, frame.Length, ct);
    }

    /// <summary>
    /// 发送关闭帧并关闭连接。
    /// </summary>
    public void Close()
    {
        if (_stream != null && _tcpClient?.Connected == true)
        {
            try
            {
                var closeFrame = new byte[] { 0x01, 0x01, 0x00, 0x00 };
                _stream.Write(closeFrame, 0, 4);
                Logger.Debug("TcpTunnel", "已发送关闭帧");
            }
            catch { }
        }
        Dispose();
    }

    // ===== 构建方法 =====

    /// <summary>
    /// 构建 init 帧: 0x05 0x01 0x81 0x53 0x03 <len:2> <auth JSON>
    /// </summary>
    private byte[] BuildInitFrame()
    {
        var authJson = BuildAuthJson();
        var authBytes = Encoding.UTF8.GetBytes(authJson);

        // 格式: 5 字节头 + 2 字节长度 + JSON
        var frame = new byte[7 + authBytes.Length];
        frame[0] = 0x05;
        frame[1] = 0x01;
        frame[2] = 0x81;
        frame[3] = 0x53;
        frame[4] = 0x03;
        frame[5] = (byte)(authBytes.Length >> 8);
        frame[6] = (byte)authBytes.Length;
        Array.Copy(authBytes, 0, frame, 7, authBytes.Length);
        return frame;
    }

    /// <summary>
    /// 构建 dest 帧: 0x05 0x01 0x01 0x01 <4B IPv4> <2B port>
    /// </summary>
    private byte[] BuildDestFrame()
    {
        var destBytes = _destIp.GetAddressBytes();
        var frame = new byte[10];
        frame[0] = 0x05;
        frame[1] = 0x01;
        frame[2] = 0x01;
        frame[3] = 0x01; // IPv4
        Array.Copy(destBytes, 0, frame, 4, 4);
        frame[8] = (byte)(_destPort >> 8);
        frame[9] = (byte)_destPort;
        return frame;
    }

    /// <summary>
    /// 构建 TCP Tunnel auth JSON。
    /// 参考 Go 源码 DialTCP 中的 msg 格式化。
    /// </summary>
    private string BuildAuthJson()
    {
        var procName = "google-chrome-stable";
        var procPath = "/usr/bin/google-chrome-stable";
        if (_destPort == 22)
        {
            procName = "ssh";
            procPath = "/usr/bin/ssh";
        }
        var procHashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(procPath));
        var procHash = Convert.ToHexString(procHashBytes);

        // 构建 env（复用 TrustEnvJson 已有的 snake_case 注解）
        var platform = OperatingSystem.IsWindows() ? "Windows"
            : OperatingSystem.IsLinux() ? "Linux"
            : "macOS";
        var trustEnv = new TrustEnvJson
        {
            Application = new ApplicationJson
            {
                Runtime = new RuntimeJson
                {
                    Process = new ProcessJson
                    {
                        Name = procName,
                        DigitalSignature = "TrustAppClosed",
                        Platform = platform,
                        Fingerprint = procHash,
                        Description = "TrustAppClosed",
                        Path = procPath,
                        Version = "TrustAppClosed",
                        SecurityEnv = "normal"
                    },
                    ProcessTrusted = "TRUSTED"
                }
            }
        };
        var envJson = JsonSerializer.Serialize(trustEnv, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });

        // 手动构建 JSON 以精确控制字段名
        var url = $"tcp://{_destAddr}";
        var sb = new StringBuilder();
        sb.Append('{');
        sb.Append($"\"sid\":\"{EscapeJson(_sid)}\",");
        sb.Append($"\"appId\":\"{EscapeJson(_appId)}\",");
        sb.Append($"\"url\":\"{EscapeJson(url)}\",");
        sb.Append($"\"deviceId\":\"{EscapeJson(_deviceId)}\",");
        sb.Append($"\"connectionId\":\"{EscapeJson(_connectionId)}\",");
        sb.Append($"\"procHash\":\"{EscapeJson(procHash)}\",");
        sb.Append($"\"userName\":\"{EscapeJson(_username)}\",");
        sb.Append("\"rcAppliedInfo\":0,");
        sb.Append("\"lang\":\"en-US\",");
        sb.Append($"\"destAddr\":\"{EscapeJson(_destAddr)}\",");
        sb.Append($"\"env\":{envJson},");
        sb.Append("\"xRequestSig\":\"\"");
        sb.Append('}');

        var unsignedJsonStr = sb.ToString();

        // 计算 xRequestSig
        var keyBytes = Convert.FromHexString(_signKeyHex);
        var dataBytes = Encoding.UTF8.GetBytes(unsignedJsonStr);
        using var hmac = new HMACSHA256(keyBytes);
        var hash = hmac.ComputeHash(dataBytes);
        var sig = Convert.ToHexString(hash).ToUpperInvariant();

        // 替换空签名为计算出的签名
        var finalJson = unsignedJsonStr.Replace("\"xRequestSig\":\"\"", $"\"xRequestSig\":\"{sig}\"");

        Logger.Debug("TcpTunnel", $"Auth JSON (无签名): {unsignedJsonStr[..Math.Min(200, unsignedJsonStr.Length)]}...");
        return finalJson;
    }

    /// <summary>
    /// 读取协议响应：期望收到 0x53 0x00 帧且内容包含 "OK"。
    /// </summary>
    private async Task ReadProtocolResponse(CancellationToken ct)
    {
        var header = new byte[2];
        if (!await TryReadFullAsync(header, ct))
            throw new InvalidOperationException("TCP Tunnel: 读取协议响应头失败");

        Logger.Debug("TcpTunnel", $"协议响应头: 0x{header[0]:X2} 0x{header[1]:X2}");

        // 可能是 0x53 0x00 (auth response) 或其他
        // Go 代码中在 init 后还可能收到 0x01 0x00 等
        if (header[0] == 0x53 && header[1] == 0x00)
        {
            var lenBytes = new byte[2];
            if (!await TryReadFullAsync(lenBytes, ct))
                throw new InvalidOperationException("TCP Tunnel: 读取协议响应长度失败");
            var length = (lenBytes[0] << 8) | lenBytes[1];
            var data = new byte[length];
            if (length > 0 && !await TryReadFullAsync(data, ct))
                throw new InvalidOperationException("TCP Tunnel: 读取协议响应数据失败");

            var responseText = Encoding.UTF8.GetString(data);
            Logger.Debug("TcpTunnel", $"协议响应: {responseText}");

            if (!responseText.Contains("OK"))
                throw new InvalidOperationException($"TCP Tunnel 连接被拒: {responseText}");
        }
        // 如果收到其他头部（如 0x01 0x00），说明已经进入数据阶段，正常
    }

    private async Task<bool> TryReadFullAsync(byte[] buffer, CancellationToken ct)
    {
        if (_stream == null) return false;
        int offset = 0;
        while (offset < buffer.Length)
        {
            var read = await _stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }

    private static string BuildConnectionId(string deviceId)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(
            Encoding.UTF8.GetBytes(deviceId)));
        var unixMicro = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;
        return $"{hash}-{unixMicro}";
    }

    private static string EscapeJson(string s)
    {
        return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stream?.Dispose();
        _tcpClient?.Dispose();
    }
}
