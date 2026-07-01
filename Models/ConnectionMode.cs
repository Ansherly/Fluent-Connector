namespace Fluent_Connector.Models;

/// <summary>
/// 应用当前仅支持 RVPN (aTrust) 模式。
/// 此类型可将来扩展为枚举。
/// </summary>
public static class ConnectionMode
{
    /// <summary>当前仅支持 RVPN。</summary>
    public const string Current = "RVPN";
}
