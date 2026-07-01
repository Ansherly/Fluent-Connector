using System;
using System.Collections.Concurrent;

namespace FluentConnector.Atrust.Logging;

/// <summary>
/// Fluent Connector 日志记录器。所有 Atrust 模块通过此类的静态方法输出日志。
/// 日志以中文格式输出，包含时间、级别、域和详情，通过 <see cref="LogReceived"/> 事件传递到 UI。
/// </summary>
public static class Logger
{
    /// <summary>
    /// 当日志被记录时触发，参数为格式化后的日志事件对象。
    /// UI 层可订阅此事件以更新日志列表。
    /// </summary>
    public static event Action<LogEvent>? LogReceived;

    private static readonly ConcurrentDictionary<string, object> _locks = new();

    /// <summary>
    /// 记录一条指定级别的日志。
    /// </summary>
    /// <param name="level">日志级别。</param>
    /// <param name="domain">事件发生域，如 "Auth" / "Tunnel" / "Proxy"。</param>
    /// <param name="message">日志消息（中文）。</param>
    public static void Log(LogLevel level, string domain, string message)
    {
        var evt = new LogEvent(level, domain, message);
        System.Diagnostics.Debug.WriteLine(evt.ToString());
        LogReceived?.Invoke(evt);
    }

    /// <summary>记录一条 Info 级别日志。</summary>
    public static void Info(string domain, string message) => Log(LogLevel.Info, domain, message);
    /// <summary>记录一条 Debug 级别日志。</summary>
    public static void Debug(string domain, string message) => Log(LogLevel.Debug, domain, message);
    /// <summary>记录一条 Warning 级别日志。</summary>
    public static void Warning(string domain, string message) => Log(LogLevel.Warning, domain, message);
    /// <summary>记录一条 Error 级别日志。</summary>
    public static void Error(string domain, string message) => Log(LogLevel.Error, domain, message);
    /// <summary>记录一条 Trace 级别日志。</summary>
    public static void Trace(string domain, string message) => Log(LogLevel.Trace, domain, message);
}
