using System.Collections.Concurrent;

namespace FluentConnector.Atrust.Tunnel;

/// <summary>
/// 连接跟踪管理器。维护五元组 -> 连接跟踪条目的映射。
/// 负责分配递增的认证 ID、支持按键和按 ID 查找。
/// 参考 Go 源码 client/atrust/l3tunnelconntrack.go。
/// </summary>
public class ConntrackManager
{
    private readonly ConcurrentDictionary<string, ConntrackEntry> _byKey = new();
    private readonly ConcurrentDictionary<ulong, ConntrackEntry> _byId = new();
    private ulong _nextAuthId = 1;

    private readonly object _lock = new();

    /// <summary>
    /// 获取或创建连接跟踪条目。
    /// </summary>
    public ConntrackEntry GetOrCreate(string key, string appId, string nodeGroupId)
    {
        if (_byKey.TryGetValue(key, out var existing))
            return existing;

        lock (_lock)
        {
            // 双重检查
            if (_byKey.TryGetValue(key, out existing))
                return existing;

            var authId = _nextAuthId++;
            var entry = new ConntrackEntry(key, authId, appId, nodeGroupId);
            _byKey[key] = entry;
            _byId[authId] = entry;
            return entry;
        }
    }

    /// <summary>
    /// 根据认证 ID 获取条目。
    /// </summary>
    public ConntrackEntry? GetById(ulong authId)
    {
        _byId.TryGetValue(authId, out var entry);
        return entry;
    }

    /// <summary>
    /// 根据键获取条目。
    /// </summary>
    public ConntrackEntry? GetByKey(string key)
    {
        _byKey.TryGetValue(key, out var entry);
        return entry;
    }

    /// <summary>
    /// 标记认证完成（由服务端响应触发）。
    /// </summary>
    public void MarkAuth(ulong authId, string token, string? error = null)
    {
        if (_byId.TryGetValue(authId, out var entry))
        {
            entry.MarkAuthenticated(token, error);
        }
    }

    /// <summary>
    /// 清理所有跟踪条目。
    /// </summary>
    public void Clear()
    {
        _byKey.Clear();
        _byId.Clear();
    }
}
