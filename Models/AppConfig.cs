namespace Fluent_Connector.Models;

/// <summary>
/// Application configuration model - maps to all settings stored in local settings.
/// </summary>
public class AppConfig
{
    // === Common ===
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public bool AutoStart { get; set; } = false;
    public bool ConnectAfterStart { get; set; } = false;
    public string LastMode { get; set; } = "RVPN";
    public string LastInterface { get; set; } = "默认";

    // === ZJUConnect (RVPN) ===
    public string Protocol { get; set; } = "aTrust";
    public string AuthName { get; set; } = "上网账号";
    public string ServerAddress { get; set; } = "rvpn.zju.edu.cn";
    public int ServerPort { get; set; } = 443;
    public int Socks5Port { get; set; } = 11080;
    public int HttpPort { get; set; } = 11081;
    public bool MultiLine { get; set; } = true;
    public bool ProxyAll { get; set; } = false;
    public bool HijackDns { get; set; } = true;
    public bool DebugMode { get; set; } = false;
    public bool TunMode { get; set; } = false;
    public bool AddRoute { get; set; } = true;
    public bool AutoReconnect { get; set; } = false;
    public int ReconnectTime { get; set; } = 1;
    public bool AutoSetProxy { get; set; } = false;
    public string TcpPortForwarding { get; set; } = "";
    public string UdpPortForwarding { get; set; } = "";

    // === L2TP ===
    public string L2tpName { get; set; } = "ZJUVPN";
    public bool L2tpAutoReconnect { get; set; } = false;
    public string L2tpCheckIp { get; set; } = "223.5.5.5";
    public int L2tpCheckTime { get; set; } = 600;
    public string L2tpGateway { get; set; } = "10.0.0.1";

    // === WebLogin ===
    public bool IntlUrl { get; set; } = false;
    public bool EnableCustomUrl { get; set; } = false;
    public string CustomUrl { get; set; } = "https://net.zju.edu.cn";

    // === Config version ===
    public int ConfigVersion { get; set; } = 2;
}
