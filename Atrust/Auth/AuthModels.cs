using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace FluentConnector.Atrust.Auth;

#pragma warning disable CS8618 // 这些 DTO 由 JSON 反序列化填充

/// <summary>
/// 认证方式信息，由 authConfig 接口返回。
/// 参考 Go 源码 AuthInfo 结构体。
/// </summary>
public class AuthInfo
{
    [JsonPropertyName("loginDomain")]
    public string LoginDomain { get; set; }

    [JsonPropertyName("authType")]
    public string AuthType { get; set; }

    [JsonPropertyName("authName")]
    public string AuthName { get; set; }

    [JsonPropertyName("loginUrl")]
    public string LoginUrl { get; set; }
}

/// <summary>
/// 用于序列/反序列化的 Cookie 数据。
/// </summary>
public class SerializableCookie
{
    [JsonPropertyName("host")]
    public string Host { get; set; }

    [JsonPropertyName("scheme")]
    public string Scheme { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; }

    [JsonPropertyName("value")]
    public string Value { get; set; }
}

/// <summary>
/// 客户端认证持久化数据（Cookie + 设备 ID）。
/// </summary>
public class ClientAuthData
{
    [JsonPropertyName("cookies")]
    public List<SerializableCookie> Cookies { get; set; } = new();

    [JsonPropertyName("device_id")]
    public string DeviceId { get; set; } = "";
}

/// <summary>
/// 登录结果，包含用户名、SID 和持久化 Cookie。
/// </summary>
public class LoginResult
{
    public string Username { get; set; } = "";
    public string Sid { get; set; } = "";
    public List<SerializableCookie> Cookies { get; set; } = new();
}

/// <summary>
/// 密码认证接口响应。
/// </summary>
public class PswResponse
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonPropertyName("data")]
    public PswData? Data { get; set; }
}

public class PswData
{
    [JsonPropertyName("ticket")]
    public string Ticket { get; set; } = "";

    [JsonPropertyName("graphCheckCodeEnable")]
    public int GraphCheckCodeEnable { get; set; }
}

/// <summary>
/// 认证检查响应，判断是否需要 MFA。
/// </summary>
public class AuthCheckResponse
{
    [JsonPropertyName("data")]
    public AuthCheckData? Data { get; set; }
}

public class AuthCheckData
{
    [JsonPropertyName("nextServiceList")]
    public List<NextService> NextServiceList { get; set; } = new();
}

public class NextService
{
    [JsonPropertyName("authId")]
    public string AuthId { get; set; } = "";
}

/// <summary>
/// 在线用户信息响应。
/// </summary>
public class OnlineInfoResponse
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("data")]
    public OnlineInfoData? Data { get; set; }
}

public class OnlineInfoData
{
    [JsonPropertyName("username")]
    public string Username { get; set; } = "";
}

/// <summary>
/// SMS 发送响应。
/// </summary>
public class SmsResponse
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";

    [JsonPropertyName("data")]
    public SmsData? Data { get; set; }
}

public class SmsData
{
    [JsonPropertyName("tips")]
    public string Tips { get; set; } = "";
}

/// <summary>
/// SMS 验证响应。
/// </summary>
public class SmsCheckResponse
{
    [JsonPropertyName("code")]
    public int Code { get; set; }
}

/// <summary>
/// 上报环境响应。
/// </summary>
public class ReportEnvResponse
{
    [JsonPropertyName("code")]
    public int Code { get; set; }
}
