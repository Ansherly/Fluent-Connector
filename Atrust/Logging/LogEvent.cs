using System;

namespace FluentConnector.Atrust.Logging;

/// <summary>
/// 单条日志事件，包含时间、级别、发生域和详情描述。
/// </summary>
public class LogEvent
{
    /// <summary>事件发生时间（UTC+8，北京时间）。</summary>
    public DateTime Timestamp { get; }
    /// <summary>日志级别。</summary>
    public LogLevel Level { get; }
    /// <summary>事件发生域，如 "Auth" / "Tunnel" / "Proxy" / "Routing" / "Service"。</summary>
    public string Domain { get; }
    /// <summary>事件详细描述。</summary>
    public string Message { get; }

    public LogEvent(LogLevel level, string domain, string message)
    {
        Timestamp = DateTime.Now;
        Level = level;
        Domain = domain;
        Message = message;
    }

    /// <summary>
    /// 格式化为中文日志字符串。
    /// 格式：[2026-06-25 12:34:56] [Info] [Auth] 密码认证成功
    /// </summary>
    public override string ToString()
    {
        var levelName = Level switch
        {
            LogLevel.Trace => "Trace",
            LogLevel.Debug => "Debug",
            LogLevel.Info => "Info",
            LogLevel.Warning => "Warning",
            LogLevel.Error => "Error",
            _ => Level.ToString()
        };
        return $"[{Timestamp:yyyy-MM-dd HH:mm:ss}] [{levelName}] [{Domain}] {Message}";
    }
}
