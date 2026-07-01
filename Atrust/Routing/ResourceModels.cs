using System.Collections.Generic;
using System.Net;

namespace FluentConnector.Atrust.Routing;

/// <summary>
/// IP 资源条目，包含 IP 范围、端口范围、协议和对应的 AppID/NodeGroupID。
/// 参考 Go 源码 client/client.go 中的 IPResource 结构体。
/// </summary>
public class IpResource
{
    /// <summary>范围起始 IP。</summary>
    public IPAddress IpMin { get; set; } = IPAddress.None;
    /// <summary>范围结束 IP。</summary>
    public IPAddress IpMax { get; set; } = IPAddress.None;
    /// <summary>端口下限。</summary>
    public int PortMin { get; set; }
    /// <summary>端口上限。</summary>
    public int PortMax { get; set; }
    /// <summary>协议（"tcp"/"udp"/"all"）。</summary>
    public string Protocol { get; set; } = "";
    /// <summary>应用 ID。</summary>
    public string AppId { get; set; } = "";
    /// <summary>节点组 ID。</summary>
    public string NodeGroupId { get; set; } = "";
}

/// <summary>
/// 域名资源条目，解析结果指向对应的端口、协议和应用。
/// 参考 Go 源码 client/client.go 中的 DomainResource 结构体。
/// </summary>
public class DomainResource
{
    /// <summary>端口下限。</summary>
    public int PortMin { get; set; }
    /// <summary>端口上限。</summary>
    public int PortMax { get; set; }
    /// <summary>协议。</summary>
    public string Protocol { get; set; } = "";
    /// <summary>应用 ID。</summary>
    public string AppId { get; set; } = "";
    /// <summary>节点组 ID。</summary>
    public string NodeGroupId { get; set; } = "";
}

/// <summary>
/// 资源解析结果，包含从服务器 clientResource API 获取的所有 VPN 路由信息。
/// </summary>
public class ResourceParseResult
{
    /// <summary>IP 资源列表。</summary>
    public List<IpResource> IpResources { get; } = new();
    /// <summary>域名资源字典（域名 -> 资源）。</summary>
    public Dictionary<string, DomainResource> DomainResources { get; } = new();
    /// <summary>DNS 映射（域名 -> IP）。</summary>
    public Dictionary<string, IPAddress> DnsMappings { get; } = new();
    /// <summary>DNS 服务器地址。</summary>
    public string? DnsServer { get; set; }
    /// <summary>主要节点组 ID。</summary>
    public string? MajorNodeGroupId { get; set; }
    /// <summary>节点组字典（组 ID -> 地址列表，地址含端口）。</summary>
    public Dictionary<string, List<string>> NodeGroups { get; } = new();
}
