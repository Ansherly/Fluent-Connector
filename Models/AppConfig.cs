namespace Fluent_Connector.Models;

/// <summary>
/// 应用程序配置模型——对应本地存储的所有设置项。
/// 当前仅支持 RVPN (aTrust) 模式。
/// </summary>
public class AppConfig
{
    // === 通用 ===
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public bool AutoStart { get; set; } = false;
    public bool ConnectAfterStart { get; set; } = false;

    // === RVPN (aTrust) ===
    public string Protocol { get; set; } = "aTrust";
    public string AuthName { get; set; } = "上网账号";
    public string ServerAddress { get; set; } = "vpn.zju.edu.cn";
    public int ServerPort { get; set; } = 443;
    public int Socks5Port { get; set; } = 11080;
    public int HttpPort { get; set; } = 11081;
    public bool ProxyAll { get; set; } = false;
    public bool AutoReconnect { get; set; } = false;
    public int ReconnectTime { get; set; } = 1;
    public bool AutoSetProxy { get; set; } = false;

    // === aTrust 持久化认证数据 ===
    public string? DeviceId { get; set; }
    public string? SignKey { get; set; }
    /// <summary>持久化会话 Cookie（JSON 序列化的 List&lt;SerializableCookie&gt;）。</summary>
    public string? CookiesJson { get; set; }

    // === 选中网卡（网页认证已移除，保留供将来使用） ===
    public string LastInterface { get; set; } = "默认";

    // === 配置版本 ===
    public int ConfigVersion { get; set; } = 3;
}
