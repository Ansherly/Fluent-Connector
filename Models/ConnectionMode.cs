namespace Fluent_Connector.Models;

/// <summary>
/// VPN connection modes supported by the application.
/// </summary>
public enum ConnectionMode
{
    RVPN,
    WebLogin,
    L2TP
}

public static class ConnectionModeExtensions
{
    public static string ToDisplayName(this ConnectionMode mode) => mode switch
    {
        ConnectionMode.RVPN => "RVPN",
        ConnectionMode.WebLogin => "网页认证登录",
        ConnectionMode.L2TP => "有线网 L2TP",
        _ => "RVPN"
    };

    public static ConnectionMode FromDisplayName(string name) => name switch
    {
        "RVPN" => ConnectionMode.RVPN,
        "网页认证登录" => ConnectionMode.WebLogin,
        "有线网 L2TP" => ConnectionMode.L2TP,
        _ => ConnectionMode.RVPN
    };
}
