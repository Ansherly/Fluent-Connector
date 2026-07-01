using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using FluentConnector.Atrust.Logging;

namespace FluentConnector.Atrust.Routing;

/// <summary>
/// 解析服务器下发的 clientResource JSON，提取 IP 资源、域名资源、节点组信息等。
/// 参考 Go 源码 client/atrust/parse.go。
/// </summary>
public static class ResourceParser
{
    /// <summary>
    /// 解析 clientResource JSON 字符串为结构化资源数据。
    /// </summary>
    public static ResourceParseResult Parse(string json, string? serverAddress = null)
    {
        var result = new ResourceParseResult();
        Logger.Info("Routing", "开始解析服务器下发的资源数据...");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        // 提取应用列表
        JsonElement appListData = default;
        if (root.TryGetProperty("data", out var data) &&
            data.TryGetProperty("appList", out var appList) &&
            appList.TryGetProperty("data", out appListData) &&
            appListData.TryGetProperty("appInfo", out var appInfo))
        {
            foreach (var app in appInfo.EnumerateArray())
            {
                if (!app.TryGetProperty("apps", out var apps)) continue;
                foreach (var appItem in apps.EnumerateArray())
                {
                    var appId = appItem.GetProperty("id").GetString() ?? "";
                    var nodeGroupId = appItem.GetProperty("nodeGroupId").GetString() ?? "";
                    if (!appItem.TryGetProperty("addressList", out var addressList)) continue;

                    foreach (var address in addressList.EnumerateArray())
                    {
                        var protocol = address.GetProperty("protocol").GetString() ?? "";
                        if (protocol != "tcp" && protocol != "udp" && protocol != "all")
                            continue;

                        // 解析端口
                        var portStr = address.GetProperty("port").GetString() ?? "";
                        ParsePortRange(portStr, out var portMin, out var portMax);

                        // 解析主机地址
                        var hostStr = address.GetProperty("host").GetString() ?? "";
                        ParseHost(hostStr, serverAddress, protocol, portMin, portMax, appId, nodeGroupId, result);

                        // 解析 DNS 映射
                        if (address.TryGetProperty("ip", out var ipElement) && ipElement.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var ipVal in ipElement.EnumerateArray())
                            {
                                var ipStr = ipVal.GetString();
                                if (!string.IsNullOrEmpty(ipStr) && IPAddress.TryParse(ipStr, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                                {
                                    var cleanHost = hostStr.Replace("*", "");
                                    result.DnsMappings[cleanHost] = ip;
                                    Logger.Debug("Routing", $"DNS 映射: {cleanHost} -> {ip}");
                                    break;
                                }
                            }
                        }
                    }
                }
            }
        }

        // 提取 DNS 服务器
        if (data.TryGetProperty("sdpPolicy", out var sdpPolicy) &&
            sdpPolicy.TryGetProperty("data", out var sdpData) &&
            sdpData.TryGetProperty("clientOption", out var clientOption))
        {
            // 尝试 FirstDNS (field "firstDNS")
            if (clientOption.TryGetProperty("dnsOption", out var dnsOption) &&
                dnsOption.TryGetProperty("firstDNS", out var firstDns))
            {
                result.DnsServer = firstDns.GetString();
            }
            else if (clientOption.TryGetProperty("dnsOptionV2", out var dnsOptionV2) &&
                     dnsOptionV2.TryGetProperty("firstDNS", out var firstDnsV2))
            {
                result.DnsServer = firstDnsV2.GetString();
            }

            if (!string.IsNullOrEmpty(result.DnsServer))
                Logger.Info("Routing", $"DNS 服务器: {result.DnsServer}");
        }

        // 提取节点组信息
        if (appListData.TryGetProperty("config", out var config) &&
            config.TryGetProperty("nodeGroupConf", out var nodeGroupConf))
        {
            // 主要节点组 ID
            if (nodeGroupConf.TryGetProperty("majorNodeGroup", out var majorNodeGroup) &&
                majorNodeGroup.TryGetProperty("id", out var majorId))
            {
                result.MajorNodeGroupId = majorId.GetString() ?? "";
                Logger.Info("Routing", $"主要节点组: {result.MajorNodeGroupId}");
            }

            // 节点组列表
            if (nodeGroupConf.TryGetProperty("nodeGroupList", out var nodeGroupList))
            {
                foreach (var nodeGroup in nodeGroupList.EnumerateArray())
                {
                    var groupId = nodeGroup.GetProperty("id").GetString() ?? "";
                    var addresses = new List<string>();

                    if (nodeGroup.TryGetProperty("addressInfo", out var addressInfo))
                    {
                        foreach (var addrInfo in addressInfo.EnumerateArray())
                        {
                            var addrType = addrInfo.GetProperty("type").GetString() ?? "";
                            if (addrType != "wan") continue;

                            var addr = addrInfo.GetProperty("address").GetString() ?? "";
                            if (addr == "{{sdpcHost}}" && serverAddress != null)
                                addr = serverAddress;
                            if (!addr.Contains(":"))
                                addr += ":441";

                            addresses.Add(addr);

                            // 记录日志
                            Logger.Debug("Routing", $"节点组 {groupId} -> {addr}");
                        }
                    }

                    if (addresses.Count > 0)
                        result.NodeGroups[groupId] = addresses;
                }
            }
        }

        Logger.Info("Routing", $"资源解析完成: {result.IpResources.Count} 个 IP 资源, {result.DomainResources.Count} 个域名, {result.NodeGroups.Count} 个节点组");

        // 将 DNS 映射扩展为 IP 路由条目
        // 服务器下发的域名资源（如 *.cc98.org）可能只有域名+IP映射，
        // 但 RouteTable 只按 IP 匹配。此处将已知的 DNS 映射转为 IP 资源，
        // 使路由表能够匹配到这些 IP。
        int dnsExpandedCount = 0;
        foreach (var (domain, ip) in result.DnsMappings)
        {
            // 精确匹配域名资源
            if (result.DomainResources.TryGetValue(domain, out var domainRes))
            {
                result.IpResources.Add(new IpResource
                {
                    IpMin = ip,
                    IpMax = ip,
                    PortMin = domainRes.PortMin,
                    PortMax = domainRes.PortMax,
                    Protocol = domainRes.Protocol,
                    AppId = domainRes.AppId,
                    NodeGroupId = domainRes.NodeGroupId
                });
                dnsExpandedCount++;
            }
        }
        if (dnsExpandedCount > 0)
            Logger.Debug("Routing", $"DNS 映射已扩展为 IP 路由: {dnsExpandedCount} 条");

        return result;
    }

    /// <summary>
    /// 解析端口号或端口范围字符串。
    /// </summary>
    private static void ParsePortRange(string portStr, out int portMin, out int portMax)
    {
        portMin = 0;
        portMax = 0;

        if (string.IsNullOrEmpty(portStr)) return;

        var parts = portStr.Split('-');
        if (parts.Length == 2)
        {
            int.TryParse(parts[0], out portMin);
            int.TryParse(parts[1], out portMax);
        }
        else
        {
            int.TryParse(portStr, out portMin);
            portMax = portMin;
        }
    }

    /// <summary>
    /// 解析主机地址字符串（可能为 IP、CIDR、IP 范围或域名）。
    /// </summary>
    private static void ParseHost(string hostStr, string? serverAddress,
        string protocol, int portMin, int portMax,
        string appId, string nodeGroupId, ResourceParseResult result)
    {
        // 尝试解析为 IP 地址
        if (IPAddress.TryParse(hostStr, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            result.IpResources.Add(new IpResource
            {
                IpMin = ip,
                IpMax = ip,
                PortMin = portMin,
                PortMax = portMax,
                Protocol = protocol,
                AppId = appId,
                NodeGroupId = nodeGroupId
            });
            return;
        }

        // 尝试解析为 CIDR
        if (hostStr.Contains('/'))
        {
            try
            {
                var parts = hostStr.Split('/');
                if (parts.Length == 2 && int.TryParse(parts[1], out var prefixLen) && prefixLen > 0 && prefixLen <= 32)
                {
                    var baseIp = IPAddress.Parse(parts[0]);
                    if (baseIp.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    {
                        var baseBytes = baseIp.GetAddressBytes();
                        var maskBytes = new byte[4];
                        for (int i = 0; i < 4; i++)
                        {
                            var bits = Math.Max(0, Math.Min(8, prefixLen - i * 8));
                            maskBytes[i] = (byte)(0xFF << (8 - bits) & 0xFF);
                        }
                        var ipMinBytes = new byte[4];
                        var ipMaxBytes = new byte[4];
                        for (int i = 0; i < 4; i++)
                        {
                            ipMinBytes[i] = (byte)(baseBytes[i] & maskBytes[i]);
                            ipMaxBytes[i] = (byte)(baseBytes[i] | ~maskBytes[i]);
                        }

                        result.IpResources.Add(new IpResource
                        {
                            IpMin = new IPAddress(ipMinBytes),
                            IpMax = new IPAddress(ipMaxBytes),
                            PortMin = portMin,
                            PortMax = portMax,
                            Protocol = protocol,
                            AppId = appId,
                            NodeGroupId = nodeGroupId
                        });
                        return;
                    }
                }
            }
            catch { /* 非有效 CIDR，继续尝试其他解析 */ }
        }

        // 尝试解析为 IP 范围 (如 "10.13.0.1-10.13.0.255")
        var dashParts = hostStr.Split('-');
        if (dashParts.Length == 2)
        {
            if (IPAddress.TryParse(dashParts[0], out var ipMin) && IPAddress.TryParse(dashParts[1], out var ipMax)
                && ipMin.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                && ipMax.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                result.IpResources.Add(new IpResource
                {
                    IpMin = ipMin,
                    IpMax = ipMax,
                    PortMin = portMin,
                    PortMax = portMax,
                    Protocol = protocol,
                    AppId = appId,
                    NodeGroupId = nodeGroupId
                });
                return;
            }
        }

        // 未能解析为 IP，视为域名
        var cleanDomain = hostStr.Replace("*", "");
        result.DomainResources[cleanDomain] = new DomainResource
        {
            PortMin = portMin,
            PortMax = portMax,
            Protocol = protocol,
            AppId = appId,
            NodeGroupId = nodeGroupId
        };
    }
}
