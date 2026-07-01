using System;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentConnector.Atrust.Auth;
using FluentConnector.Atrust.Tcpip;

namespace FluentConnector.Atrust.Tunnel;

/// <summary>
/// L3 隧道认证请求构建工具。
/// 负责构建 authRequestIP JSON、计算 xRequestSig 等。
/// 参考 Go 源码 client/atrust/l3tunnelconn.go 中的 buildAuthRequest()。
/// </summary>
public static class TunnelAuth
{

    /// <summary>
    /// 构建认证请求 JSON 字节。
    /// </summary>
    public static byte[] BuildAuthRequest(string sid, string signKeyHex, string deviceId,
        string username, PacketMeta meta, ConntrackEntry ct)
    {
        var url = $"tcp:{meta.DstIp}:{meta.DstPort}";
        var connectionId = BuildConnectionId(deviceId);
        var env = BuildTrustEnv(deviceId);
        var procHash = ComputeProcHash();

        var req = new AuthRequestJson
        {
            Sid = sid,
            AppId = ct.AppId,
            Url = url,
            DeviceId = deviceId,
            ConnectionId = connectionId,
            Env = env,
            ConntrackHash = ct.AuthId,
            Lang = "en-US",
            Ip = new AuthRequestIp
            {
                Atype = 0x0800,
                Protocol = (int)meta.Protocol,
                DestAddr = meta.DstIp.ToString(),
                DestPort = meta.DstPort,
                SrcAddr = meta.SrcIp.ToString(),
                SrcPort = meta.SrcPort,
            },
            ProcHash = procHash,
            XRequestSig = ""
        };

        // 序列化无签名的请求
        var unsignedJson = JsonSerializer.Serialize(req, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });

        // 计算签名
        var sig = ComputeXRequestSig(signKeyHex, unsignedJson);
        req.XRequestSig = sig;

        // 重新序列化完整请求
        return JsonSerializer.SerializeToUtf8Bytes(req, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
    }

    /// <summary>
    /// 构建信任环境 JSON。
    /// 参考 Go 源码 defaultEnv()。
    /// </summary>
    public static TrustEnvJson BuildTrustEnv(string deviceId)
    {
        var platform = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "Windows"
            : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? "Linux"
            : "macOS";

        var procPath = Environment.ProcessPath ?? "FluentConnector.exe";
        var procName = System.IO.Path.GetFileName(procPath);
        var fingerprint = ComputeSha256Hex(procPath);

        return new TrustEnvJson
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
                        Fingerprint = fingerprint,
                        Description = "TrustAppClosed",
                        Path = procPath,
                        Version = "TrustAppClosed",
                        SecurityEnv = "normal"
                    },
                    ProcessTrusted = "TRUSTED"
                }
            }
        };
    }

    /// <summary>
    /// 计算 xRequestSig。
    /// xRequestSig = uppercase hex(HMAC-SHA256(signKey, unsignedJSON))
    /// 参考 Go 源码 calcXRequestSig()。
    /// </summary>
    public static string ComputeXRequestSig(string signKeyHex, string unsignedJson)
    {
        var keyBytes = Encoding.UTF8.GetBytes(signKeyHex);
        var dataBytes = Encoding.UTF8.GetBytes(unsignedJson);

        using var hmac = new HMACSHA256(keyBytes);
        var hash = hmac.ComputeHash(dataBytes);
        return Convert.ToHexString(hash).ToUpperInvariant();
    }

    /// <summary>
    /// 构建连接 ID。
    /// connectionId = fmt.Sprintf("%X-%d", md5(deviceID), unixMicro())
    /// 参考 Go 源码 buildConnectionID()。
    /// </summary>
    public static string BuildConnectionId(string deviceId)
    {
        var md5Hex = CryptoHelper.Md5Hex(deviceId);
        var unixMicro = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000;
        return $"{md5Hex}-{unixMicro}";
    }

    /// <summary>
    /// 计算进程路径的 SHA256 指纹（hex 大写），用于 procHash。
    /// </summary>
    private static string ComputeProcHash()
    {
        var procPath = Environment.ProcessPath ?? "FluentConnector.exe";
        return ComputeSha256Hex(procPath);
    }

    private static string ComputeSha256Hex(string input)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(input);
        var hash = System.Security.Cryptography.SHA256.HashData(bytes);
        return Convert.ToHexString(hash);
    }
}

// JSON 模型，用于序列化隧道认证请求
public class AuthRequestJson
{
    [JsonPropertyName("sid")]
    public string Sid { get; set; } = "";

    [JsonPropertyName("appId")]
    public string AppId { get; set; } = "";

    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = "";

    [JsonPropertyName("connectionId")]
    public string ConnectionId { get; set; } = "";

    [JsonPropertyName("env")]
    public TrustEnvJson? Env { get; set; }

    [JsonPropertyName("conntrackHash")]
    public ulong ConntrackHash { get; set; }

    [JsonPropertyName("lang")]
    public string Lang { get; set; } = "en-US";

    [JsonPropertyName("ip")]
    public AuthRequestIp Ip { get; set; } = new();

    [JsonPropertyName("procHash")]
    public string ProcHash { get; set; } = "";

    [JsonPropertyName("xRequestSig")]
    public string XRequestSig { get; set; } = "";
}

public class AuthRequestIp
{
    [JsonPropertyName("atype")]
    public int Atype { get; set; }

    [JsonPropertyName("protocol")]
    public int Protocol { get; set; }

    [JsonPropertyName("destAddr")]
    public string DestAddr { get; set; } = "";

    [JsonPropertyName("destPort")]
    public ushort DestPort { get; set; }

    [JsonPropertyName("srcAddr")]
    public string SrcAddr { get; set; } = "";

    [JsonPropertyName("srcPort")]
    public ushort SrcPort { get; set; }
}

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
