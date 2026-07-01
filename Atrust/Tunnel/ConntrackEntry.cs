using System.Threading.Tasks;

namespace FluentConnector.Atrust.Tunnel;

/// <summary>
/// 连接跟踪条目。记录一条 TCP/UDP 流的认证状态和连接令牌。
/// 参考 Go 源码 client/atrust/l3tunnelconntrack.go 中的 conntrack 结构体。
/// </summary>
public class ConntrackEntry
{
    /// <summary>五元组键。</summary>
    public string Key { get; }
    /// <summary>递增的认证 ID，用于匹配服务端响应。</summary>
    public ulong AuthId { get; }
    /// <summary>连接令牌，认证通过后由服务端下发。</summary>
    public string ConnectToken { get; set; } = "";
    /// <summary>应用 ID。</summary>
    public string AppId { get; }
    /// <summary>节点组 ID。</summary>
    public string NodeGroupId { get; }
    /// <summary>是否已完成认证。</summary>
    public bool IsAuthenticated { get; private set; }
    /// <summary>认证错误（如有）。</summary>
    public string? AuthError { get; private set; }

    private readonly TaskCompletionSource<bool> _authTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ConntrackEntry(string key, ulong authId, string appId, string nodeGroupId)
    {
        Key = key;
        AuthId = authId;
        AppId = appId;
        NodeGroupId = nodeGroupId;
    }

    /// <summary>
    /// 标记认证完成。
    /// </summary>
    public void MarkAuthenticated(string token, string? error = null)
    {
        ConnectToken = token;
        AuthError = error;
        IsAuthenticated = true;
        _authTcs.TrySetResult(error == null);
    }

    /// <summary>
    /// 等待认证完成。
    /// </summary>
    public Task<bool> WaitForAuthAsync()
    {
        if (IsAuthenticated)
            return Task.FromResult(AuthError == null);
        return _authTcs.Task;
    }
}
