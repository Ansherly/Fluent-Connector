using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;
using FluentConnector.Atrust.Logging;

namespace FluentConnector.Atrust.Routing;

/// <summary>
/// 节点选择器：通过 TCP ping 检测各节点延迟，选择最优节点。
/// 参考 Go 源码 client/atrust/node.go。
/// </summary>
public class NodeSelector
{
    private readonly ConcurrentDictionary<string, string> _bestNodes = new();
    private readonly object _lock = new();
    private bool _disposed;

    /// <summary>
    /// 获取指定节点组的最优节点地址。
    /// </summary>
    public string? GetBestNode(string nodeGroupId)
    {
        _bestNodes.TryGetValue(nodeGroupId, out var addr);
        return addr;
    }

    /// <summary>
    /// 获取所有最优节点映射。
    /// </summary>
    public IReadOnlyDictionary<string, string> AllBestNodes =>
        new Dictionary<string, string>(_bestNodes);

    /// <summary>
    /// 对所有节点组执行 TCP ping，选择延迟最低的节点。
    /// 参考 Go 源码 node.go 中的 getBestNodes()。
    /// </summary>
    public async Task UpdateBestNodesAsync(Dictionary<string, List<string>> nodeGroups, int pingTimeoutMs = 1000)
    {
        if (_disposed) return;

        Logger.Info("Routing", "开始选择最优节点...");

        var tasks = nodeGroups.Select(async kvp =>
        {
            var groupId = kvp.Key;
            var addresses = kvp.Value;

            if (addresses.Count == 0) return;
            if (addresses.Count == 1)
            {
                lock (_lock) _bestNodes[groupId] = addresses[0];
                Logger.Info("Routing", $"节点组 {groupId}: 唯一节点 {addresses[0]}");
                return;
            }

            // 对每个地址执行 TCP ping（连接测试）
            var pingTasks = addresses.Select(async addr =>
            {
                try
                {
                    var hostPort = addr.Split(':');
                    var host = hostPort[0];
                    var port = hostPort.Length > 1 ? int.Parse(hostPort[1]) : 441;

                    // 三次探测取平均，每次使用独立的 TcpClient 和独立计时
                    long totalMs = 0;
                    int successCount = 0;
                    for (int i = 0; i < 3; i++)
                    {
                        try
                        {
                            using var probeClient = new TcpClient();
                            var probeSw = System.Diagnostics.Stopwatch.StartNew();
                            var connectTask = probeClient.ConnectAsync(host, port);
                            if (await Task.WhenAny(connectTask, Task.Delay(pingTimeoutMs)) == connectTask)
                            {
                                if (probeClient.Connected)
                                {
                                    totalMs += probeSw.ElapsedMilliseconds;
                                    successCount++;
                                }
                            }
                        }
                        catch { }
                    }

                    if (successCount > 0)
                    {
                        var avgMs = totalMs / successCount;
                        return (Address: addr, AvgLatencyMs: avgMs, Success: true);
                    }
                }
                catch { }
                return (Address: addr, AvgLatencyMs: long.MaxValue, Success: false);
            }).ToArray();

            var results = await Task.WhenAll(pingTasks);
            var successful = results.Where(r => r.Success).ToArray();

            if (successful.Length > 0)
            {
                var best = successful.OrderBy(r => r.AvgLatencyMs).First();
                lock (_lock) _bestNodes[groupId] = best.Address;
                Logger.Info("Routing", $"节点组 {groupId}: 最优节点 {best.Address} (延迟 {best.AvgLatencyMs}ms)");
            }
            else if (addresses.Count > 0)
            {
                // 全部失败则取第一个地址
                lock (_lock) _bestNodes[groupId] = addresses[0];
                Logger.Warning("Routing", $"节点组 {groupId}: 所有节点 ping 失败，使用默认 {addresses[0]}");
            }
        });

        await Task.WhenAll(tasks);
        Logger.Info("Routing", $"最优节点选择完成: {_bestNodes.Count} 个节点组");
    }

    /// <summary>
    /// 更新指定节点组的最优节点。
    /// </summary>
    public void SetBestNode(string nodeGroupId, string address)
    {
        _bestNodes[nodeGroupId] = address;
    }

    public void Dispose()
    {
        _disposed = true;
        _bestNodes.Clear();
    }
}
