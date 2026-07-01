using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using FluentConnector.Atrust.Logging;

namespace FluentConnector.Atrust.Routing;

/// <summary>
/// 路由表：根据目标 IP、端口和协议查找对应的应用 ID 和节点组 ID。
/// 参考 Go 源码 client/atrust/l3tunnelpacket.go 中的 processIPV4 逻辑。
/// </summary>
public class RouteTable
{
    private readonly List<IpResource> _ipResources;

    /// <summary>
    /// 资源未找到时的错误信息。
    /// </summary>
    public const string ResourceNotFound = "resource not found";

    public RouteTable(List<IpResource> ipResources)
    {
        _ipResources = ipResources.OrderBy(r => IpToUint(r.IpMin)).ToList();
    }

    /// <summary>
    /// 根据目标 IP、端口和协议匹配路由。
    /// </summary>
    /// <param name="dstIp">目标 IP 地址。</param>
    /// <param name="dstPort">目标端口号。</param>
    /// <param name="protocol">协议（"tcp"/"udp"/"all"）。</param>
    /// <param name="appId">输出：匹配的应用 ID。</param>
    /// <param name="nodeGroupId">输出：匹配的节点组 ID。</param>
    /// <returns>是否找到匹配路由。</returns>
    public bool Match(IPAddress dstIp, int dstPort, string protocol, out string appId, out string nodeGroupId)
    {
        appId = "";
        nodeGroupId = "";

        var ipUint = IpToUint(dstIp);
        if (ipUint == 0)
            return false;

        foreach (var resource in _ipResources)
        {
            var ipMin = IpToUint(resource.IpMin);
            var ipMax = IpToUint(resource.IpMax);

            if (ipUint >= ipMin && ipUint <= ipMax)
            {
                // 检查端口
                if (dstPort < resource.PortMin || dstPort > resource.PortMax)
                    continue;

                // 检查协议
                if (resource.Protocol != "all" && !resource.Protocol.Equals(protocol, StringComparison.OrdinalIgnoreCase))
                    continue;

                appId = resource.AppId;
                nodeGroupId = resource.NodeGroupId;
                Logger.Trace("Route", $"匹配: {dstIp}:{dstPort}/{protocol} -> appId={appId}, nodeGroup={nodeGroupId}, ip范围={resource.IpMin}-{resource.IpMax}");
                return true;
            }
        }

        Logger.Trace("Route", $"无匹配: {dstIp}:{dstPort}/{protocol} (共 {_ipResources.Count} 条路由)");        return false;
    }

    /// <summary>
    /// 将 IPAddress 转换为 uint 以便范围比较。
    /// </summary>
    private static uint IpToUint(IPAddress ip)
    {
        try
        {
            var bytes = ip.GetAddressBytes();
            if (bytes.Length != 4) return 0;
            return (uint)((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
        }
        catch
        {
            return 0;
        }
    }
}
