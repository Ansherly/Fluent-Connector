using System.Collections.Generic;

namespace Fluent_Connector.Models;

/// <summary>
/// Result of network environment detection.
/// </summary>
public class NetworkDetectResult
{
    public bool IsDefaultDnsAvailable { get; set; }
    public bool IsZjuNet { get; set; }
    public bool IsZjuDnsCorrect { get; set; }
    public bool IsZjuWlan { get; set; }
    public bool IsZjuWlanSecure { get; set; }
    public bool IsZjuLan { get; set; }
    public string ZjuLanGateway { get; set; } = "";
    public bool IsInternetAvailable { get; set; }
    public bool IsProxyEnabled { get; set; }

    public override string ToString()
    {
        var parts = new List<string>
        {
            $"默认 DNS 可用：{(IsDefaultDnsAvailable ? "是" : "否")}",
            $"ZJU 校园网：{(IsZjuNet ? "是" : "否")}",
            $"ZJU 内网 DNS 解析：{(IsZjuDnsCorrect ? "是" : "否")}",
            $"ZJUWLAN：{(IsZjuWlan ? "是" : "否")}",
            $"ZJUWLAN-Secure：{(IsZjuWlanSecure ? "是" : "否")}",
            $"ZJU 有线网：{(IsZjuLan ? "是" : "否")}"
        };
        if (IsZjuLan)
            parts.Add($"ZJU 有线网网关：{ZjuLanGateway}");
        parts.Add($"互联网连接：{(IsInternetAvailable ? "是" : "否")}");
        parts.Add($"是否启用代理：{(IsProxyEnabled ? "是" : "否")}");
        return string.Join(" | ", parts);
    }
}
