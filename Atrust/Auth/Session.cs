using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentConnector.Atrust.Logging;

namespace FluentConnector.Atrust.Auth;

/// <summary>
/// aTrust 认证 HTTP 会话管理器。
/// 维护 Cookie 容器、CSRF Token、RSA 公钥等会话状态。
/// 提供所有认证相关 API 的封装。
/// 参考 Go 源码 client/atrust/auth/auth.go + request.go。
/// </summary>
public class Session : IDisposable
{
    private const string UserAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) aTrustTray/2.4.10.50 Chrome/83.0.4103.94 Electron/9.0.2 Safari/537.36 aTrustTray-Linux-Plat-Ubuntu-x64 SPCClientType";

    private readonly HttpClient _client;
    private readonly HttpClientHandler _handler;
    private readonly string _baseHost;
    private readonly string _baseUrl;
    private readonly string _rid;
    private readonly string _domain;

    private string _deviceId = "";
    private string _env = "";
    private string _csrfToken = "";
    private string _pubKey = "";
    private string _pubKeyExp = "";
    private string _antiReplayRand = "";
    private string _portalProtocolKey = "";

    /// <summary>会话票据，由密码/SMS 认证成功后的服务端返回。</summary>
    public string Ticket { get; private set; } = "";

    /// <summary>当前 Cookie 容器，可导出用于持久化。</summary>
    public CookieContainer CookieContainer => _handler.CookieContainer;

    /// <summary>设备 ID。</summary>
    public string DeviceId => _deviceId;

    /// <summary>服务端推送的公钥 RSA-N（hex），用于密码加密。</summary>
    public string PubKey => _pubKey;
    /// <summary>服务端推送的公钥 RSA-E（十进制），用于密码加密。</summary>
    public string PubKeyExp => _pubKeyExp;
    /// <summary>防重放随机字符串。</summary>
    public string AntiReplayRand => _antiReplayRand;
    /// <summary>服务端下发的 portalProtocolKey，用于隧道 HMAC 签名。</summary>
    public string PortalProtocolKey => _portalProtocolKey;

    /// <summary>
    /// 创建新的 aTrust 会话。
    /// </summary>
    /// <param name="server">服务器地址（域名或 IP，不包含协议和端口）。</param>
    /// <param name="domain">登录域，如 "Radius"。</param>
    public Session(string server, string domain = "Radius")
    {
        _domain = domain;
        _baseHost = server;
        _baseUrl = "https://" + server;
        _rid = Convert.ToBase64String(Encoding.UTF8.GetBytes(server));

        _handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true // 跳过证书验证
        };

        _client = new HttpClient(_handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        _client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
    }

    /// <summary>
    /// 设置持久化的 Cookie 和设备 ID（用于恢复会话）。
    /// </summary>
    public void LoadAuthData(List<SerializableCookie> cookies, string deviceId)
    {
        _deviceId = deviceId;
        _env = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{deviceId}\"}}"));

        foreach (var cookie in cookies)
        {
            var uri = new Uri($"{cookie.Scheme}://{cookie.Host}");
            _handler.CookieContainer.SetCookies(uri, $"{cookie.Name}={cookie.Value}");
        }
    }

    /// <summary>
    /// 获取当前会话中所有 Cookie（用于持久化）。
    /// </summary>
    public List<SerializableCookie> GetCookies()
    {
        var cookies = new List<SerializableCookie>();
        var uri = new Uri(_baseUrl);
        var collection = _handler.CookieContainer.GetCookies(uri);
        foreach (System.Net.Cookie c in collection)
        {
            cookies.Add(new SerializableCookie
            {
                Host = _baseHost,
                Scheme = "https",
                Name = c.Name,
                Value = c.Value
            });
        }
        return cookies;
    }

    /// <summary>
    /// 生成随机 x-sdp-traceid（8 位 hex）。
    /// </summary>
    private string NewTraceId()
    {
        var bytes = new byte[4];
        System.Random.Shared.NextBytes(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// 获取 authConfig（初始化）。设置 deviceId 和 env。
    /// </summary>
    public async Task<(int IsLogin, List<AuthInfo> AuthInfoList)> AuthConfigInitAsync(string? deviceId = null)
    {
        if (!string.IsNullOrEmpty(deviceId))
        {
            _deviceId = deviceId;
            _env = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{{\"deviceId\":\"{deviceId}\"}}"));
        }

        var url = $"{_baseUrl}/passport/v1/public/authConfig?clientType=SDPClient&platform=Linux&lang=en-US&needTicket=1";

        Logger.Debug("Auth", $"GET {url}");

        // 尝试不加 x-csrf-token（首次调用时为空）
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("x-sdp-rid", _rid);
        request.Headers.TryAddWithoutValidation("x-sdp-traceid", NewTraceId());
        // 首次调用不加 x-csrf-token（它还没获取到）

        var response = await _client.SendAsync(request);
        var statusCode = (int)response.StatusCode;
        Logger.Debug("Auth", $"authConfig 响应: HTTP {statusCode}, body {response.Content.Headers.ContentLength ?? 0} 字节");

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync();
            Logger.Error("Auth", $"authConfig 请求失败: {statusCode}");
            Logger.Error("Auth", $"请求 URL: {url}");
            Logger.Error("Auth", $"响应体: {(errorBody.Length > 500 ? errorBody[..500] + "..." : errorBody)}");
            response.EnsureSuccessStatusCode();
        }
        var body = await response.Content.ReadAsStringAsync();

        Logger.Trace("Auth", $"authConfig 响应全文: {body}");

        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");

        // csrfToken 现在位于 data.security.csrfToken
        if (data.TryGetProperty("security", out var security) &&
            security.TryGetProperty("csrfToken", out var csrfEl))
        {
            _csrfToken = csrfEl.GetString() ?? "";
        }
        else
        {
            // 兼容旧格式: data.csrfToken
            _csrfToken = data.TryGetProperty("csrfToken", out var oldCsrf) ? oldCsrf.GetString() ?? "" : "";
        }

        _pubKey = data.TryGetProperty("pubKey", out var pubKeyEl) ? pubKeyEl.GetString() ?? "" : "";
        _pubKeyExp = data.TryGetProperty("pubKeyExp", out var pubKeyExpEl) ? pubKeyExpEl.GetString() ?? "" : "";
        _antiReplayRand = data.TryGetProperty("antiReplayRand", out var antiReplayEl) ? antiReplayEl.GetString() ?? "" : "";
        _portalProtocolKey = data.TryGetProperty("portalProtocolKey", out var ppkEl) ? ppkEl.GetString() ?? "" : "";
        var isLogin = data.TryGetProperty("isLogin", out var isLoginEl) ? isLoginEl.GetInt32() : 0;

        var authInfoList = new List<AuthInfo>();
        if (data.TryGetProperty("authServerInfoList", out var authList))
        {
            foreach (var item in authList.EnumerateArray())
            {
                authInfoList.Add(new AuthInfo
                {
                    LoginDomain = item.GetProperty("loginDomain").GetString() ?? "",
                    AuthType = item.GetProperty("authType").GetString() ?? "",
                    AuthName = item.GetProperty("authName").GetString() ?? "",
                    LoginUrl = item.GetProperty("loginUrl").GetString() ?? "",
                });
            }
        }

        Logger.Info("Auth", $"authConfig: isLogin={isLogin}, csrfToken={_csrfToken[..Math.Min(8, _csrfToken.Length)]}..., pubKey={_pubKey[..Math.Min(16, _pubKey.Length)]}...");
        Logger.Info("Auth", $"可用认证方式: {string.Join(", ", authInfoList.ConvertAll(a => $"{a.AuthType}({a.LoginDomain})"))}");

        return (isLogin, authInfoList);
    }

    /// <summary>
    /// 密码认证（RSA 加密密码，支持图形验证码）。
    /// </summary>
    public async Task<(int Code, string Message, string Ticket, int GraphCheckCodeEnable)> PswAsync(string username, string password, string loginDomain, string? graphCheckCode = null)
    {
        Logger.Info("Auth", "POST /passport/v1/auth/psw (密码认证)");

        var encryptedPwd = CryptoHelper.RsaEncryptPkcs1V15(password + "_" + _antiReplayRand, _pubKey, _pubKeyExp);

        var payload = new Dictionary<string, object>
        {
            ["username"] = $"{username}@{loginDomain}",
            ["password"] = encryptedPwd,
            ["rememberPwd"] = "0",
        };

        if (!string.IsNullOrEmpty(graphCheckCode))
            payload["graphCheckCode"] = graphCheckCode;

        var jsonPayload = JsonSerializer.Serialize(payload);
        var url = $"{_baseUrl}/passport/v1/auth/psw?clientType=SDPClient&platform=Linux&lang=en-US";

        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-csrf-token", _csrfToken);
        request.Headers.Add("x-sdp-rid", _rid);
        request.Headers.Add("x-sdp-traceid", NewTraceId());
        request.Headers.Add("x-sdp-env", _env);

        var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Logger.Trace("Auth", $"psw 响应: {body}");

        var result = JsonSerializer.Deserialize<PswResponse>(body);
        if (result == null)
            throw new InvalidOperationException("psw 响应解析失败");

        if (result.Code != 0 || !string.IsNullOrEmpty(result.Message))
            Logger.Warning("Auth", $"登录返回: Code={result.Code}, Message={result.Message}");

        Ticket = result.Data?.Ticket ?? "";
        return (result.Code, result.Message, Ticket, result.Data?.GraphCheckCodeEnable ?? 0);
    }

    /// <summary>
    /// 获取图形验证码图片。
    /// </summary>
    public async Task<byte[]> CheckCodeAsync()
    {
        Logger.Info("Auth", "GET /passport/v1/public/checkCode (获取图形验证码)");

        var url = $"{_baseUrl}/passport/v1/public/checkCode?clientType=SDPClient&platform=Linux&lang=en-US&rnd={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("User-Agent", UserAgent);
        request.Headers.Add("Accept", "image/webp,image/apng,image/*,*/*;q=0.8");

        var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var imageData = await response.Content.ReadAsByteArrayAsync();

        Logger.Debug("Auth", $"验证码图片: {imageData.Length} 字节");
        return imageData;
    }

    /// <summary>
    /// 上报设备环境。
    /// </summary>
    public async Task ReportEnvAsync()
    {
        Logger.Info("Auth", "POST /controller/v1/public/reportEnv");

        var payload = new Dictionary<string, object>
        {
            ["ticket"] = Ticket,
            ["deviceId"] = _deviceId,
            ["env"] = new Dictionary<string, object>
            {
                ["endpoint"] = new Dictionary<string, object>
                {
                    ["device_id"] = _deviceId,
                    ["device"] = new Dictionary<string, object>
                    {
                        ["type"] = "browser"
                    }
                }
            }
        };

        var jsonPayload = JsonSerializer.Serialize(payload);
        Logger.Trace("Auth", $"reportEnv 请求体: {jsonPayload}");

        var url = $"{_baseUrl}/controller/v1/public/reportEnv?clientType=SDPClient&platform=Linux&lang=en-US";

        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-csrf-token", _csrfToken);
        request.Headers.Add("x-sdp-traceid", NewTraceId());

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Logger.Debug("Auth", $"reportEnv 响应 (HTTP {(int)response.StatusCode}): {body}");

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"reportEnv 失败: HTTP {(int)response.StatusCode}, 响应: {body}");
        }

        var result = JsonSerializer.Deserialize<ReportEnvResponse>(body);
        if (result == null || result.Code != 0)
            throw new InvalidOperationException($"reportEnv 失败: {body}");
    }

    /// <summary>
    /// 认证检查（判断是否需要 SMS MFA）。
    /// </summary>
    public async Task<string?> AuthCheckAsync()
    {
        Logger.Info("Auth", "GET /passport/v1/auth/authCheck");

        var url = $"{_baseUrl}/passport/v1/auth/authCheck?clientType=SDPClient&platform=Linux&lang=en-US";

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-csrf-token", _csrfToken);
        request.Headers.Add("x-sdp-rid", _rid);
        request.Headers.Add("x-sdp-traceid", NewTraceId());

        var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Logger.Trace("Auth", $"authCheck 响应: {body}");

        var result = JsonSerializer.Deserialize<AuthCheckResponse>(body);
        if (result?.Data?.NextServiceList?.Count > 0)
        {
            var authId = result.Data.NextServiceList[0].AuthId;
            if (!string.IsNullOrEmpty(authId))
            {
                Logger.Info("Auth", $"需要 MFA 认证: authId={authId}");
                return authId;
            }
        }

        return null;
    }

    /// <summary>
    /// 发送短信验证码。
    /// </summary>
    public async Task SmsSendAsync(string authId)
    {
        Logger.Info("Auth", "GET /passport/v1/auth/sms?action=sendsms (发送短信)");

        var url = $"{_baseUrl}/passport/v1/auth/sms?action=sendsms&isPrevEffect=0&taskId=&authId={authId}&clientType=SDPClient&platform=Linux&lang=en-US";

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-csrf-token", _csrfToken);
        request.Headers.Add("x-sdp-rid", _rid);
        request.Headers.Add("x-sdp-traceid", NewTraceId());

        var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Logger.Trace("Auth", $"smsSend 响应: {body}");

        var result = JsonSerializer.Deserialize<SmsResponse>(body);
        if (result == null)
            throw new InvalidOperationException("smsSend 响应解析失败");

        if (result.Code != 0 && result.Code != 75500401)
            throw new InvalidOperationException($"发送短信失败: Code={result.Code}, Message={result.Message}");

        Logger.Info("Auth", $"短信已发送: {result.Message}");
    }

    /// <summary>
    /// 验证短信验证码。
    /// </summary>
    public async Task SmsCheckAsync(string authId, string code)
    {
        Logger.Info("Auth", "POST /passport/v1/auth/sms?action=checkcode");

        var payload = new Dictionary<string, object>
        {
            ["isPrevEffect"] = false,
            ["code"] = code,
            ["skipSecondaryAuth"] = "0",
            ["taskId"] = "",
            ["authId"] = authId,
        };

        var jsonPayload = JsonSerializer.Serialize(payload);
        var url = $"{_baseUrl}/passport/v1/auth/sms?action=checkcode&clientType=SDPClient&platform=Linux&lang=en-US";

        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-csrf-token", _csrfToken);
        request.Headers.Add("x-sdp-rid", _rid);
        request.Headers.Add("x-sdp-traceid", NewTraceId());

        var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Logger.Trace("Auth", $"smsCheck 响应: {body}");

        var result = JsonSerializer.Deserialize<SmsCheckResponse>(body);
        if (result == null || result.Code != 0)
            throw new InvalidOperationException($"短信验证失败: {body}");
    }

    /// <summary>
    /// 获取在线用户信息。
    /// </summary>
    public async Task<string> OnlineInfoAsync()
    {
        Logger.Info("Auth", "GET /passport/v1/user/onlineInfo");

        var url = $"{_baseUrl}/passport/v1/user/onlineInfo?clientType=SDPClient&platform=Linux&lang=en-US";

        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("x-csrf-token", _csrfToken);
        request.Headers.Add("x-sdp-rid", _rid);
        request.Headers.Add("x-sdp-traceid", NewTraceId());

        var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();
        Logger.Trace("Auth", $"onlineInfo 响应: {body}");

        var result = JsonSerializer.Deserialize<OnlineInfoResponse>(body);
        if (result == null || result.Code != 0 || result.Data == null)
            throw new InvalidOperationException($"获取用户信息失败: {body}");

        Logger.Info("Auth", $"当前用户: {result.Data.Username}");
        return result.Data.Username;
    }

    /// <summary>
    /// 获取客户端资源数据。
    /// </summary>
    public async Task<string> ClientResourceAsync()
    {
        Logger.Info("Auth", "POST /controller/v1/user/clientResource");

        var payload = new Dictionary<string, object>
        {
            ["resourceType"] = new Dictionary<string, object>
            {
                ["sdpPolicy"] = new { },
                ["appList"] = new { },
                ["favoriteAppList"] = new { },
                ["featureCenter"] = new { },
                ["uemSpace"] = new Dictionary<string, object>
                {
                    ["params"] = new Dictionary<string, string> { ["action"] = "login" }
                }
            }
        };

        var jsonPayload = JsonSerializer.Serialize(payload);
        var url = $"{_baseUrl}/controller/v1/user/clientResource?clientType=SDPClient&platform=Linux&lang=en-US";

        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("x-csrf-token", _csrfToken);
        request.Headers.Add("x-sdp-rid", _rid);
        request.Headers.Add("x-sdp-traceid", NewTraceId());

        var response = await _client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadAsStringAsync();

        Logger.Info("Auth", $"资源数据已获取: {body.Length} 字符");
        return body;
    }

    /// <summary>
    /// 执行完整登录流程（密码认证 + 可选 SMS MFA）。
    /// </summary>
    public async Task<LoginResult> LoginAsync(string username, string password, string loginDomain,
        Func<byte[], Task<string>>? captchaHandler = null,
        Func<Task<string>>? smsCodeHandler = null,
        string? deviceId = null)
    {
        // Step 1: 初始化 authConfig
        var (isLogin, authInfoList) = await AuthConfigInitAsync(deviceId);

        if (isLogin == 1)
        {
            Logger.Info("Auth", "会话已登录，跳过认证");
            var onlineUser = await OnlineInfoAsync();
            return new LoginResult
            {
                Username = onlineUser,
                Sid = GetSidFromCookie(),
                Cookies = GetCookies()
            };
        }

        // Step 2: 查找匹配的认证方式
        var foundAuthType = "auth/psw";
        Logger.Info("Auth", $"使用认证方式: {foundAuthType}, 登录域: {loginDomain}");

        // Step 3: 密码认证（含图形验证码重试循环）
        var graphCheckCode = "";
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            var (code, message, ticket, gccEnabled) = await PswAsync(username, password, loginDomain, graphCheckCode);

            if (code == 0)
            {
                Logger.Info("Auth", "密码认证成功");
                break;
            }

            Logger.Warning("Auth", $"密码认证失败: Code={code}, Message={message}");
            if (attempt >= 5)
                throw new InvalidOperationException($"密码认证失败({code}): {message}");

            // 需要图形验证码：服务端要求(gccEnabled==1)，或上次使用验证码后认证仍失败（验证码已消耗）
            if (gccEnabled == 1 || !string.IsNullOrEmpty(graphCheckCode))
            {
                Logger.Info("Auth", $"需要图形验证码 (第{attempt}次)");
                if (captchaHandler == null)
                    throw new InvalidOperationException("需要图形验证码，但未提供 captchaHandler");

                // 重新获取 authConfig（CSRF token 会刷新）
                await AuthConfigInitAsync(_deviceId);

                // 获取新的验证码图片（每次重试都必须重新获取，验证码一次性使用）
                var imageData = await CheckCodeAsync();

                // 调用回调让 UI 显示验证码并获取用户输入
                graphCheckCode = await captchaHandler(imageData);
                Logger.Debug("Auth", $"图形验证码已提交: {graphCheckCode}");
            }
        }

        // Step 4: reportEnv
        await ReportEnvAsync();

        // Step 5: authCheck (MFA)
        var authId = await AuthCheckAsync();
        if (!string.IsNullOrEmpty(authId))
        {
            Logger.Info("Auth", "需要短信验证码 MFA");

            // 发送短信
            await SmsSendAsync(authId);

            // 通过回调获取 SMS 验证码（由 UI 处理）
            if (smsCodeHandler == null)
                throw new InvalidOperationException("需要短信验证码，但未提供 smsCodeHandler");

            var smsCode = await smsCodeHandler();
            if (string.IsNullOrEmpty(smsCode))
                throw new InvalidOperationException("短信验证码为空");

            // 验证短信验证码
            await SmsCheckAsync(authId, smsCode);
            Logger.Info("Auth", "短信验证成功");
        }

        // Step 6: onlineInfo
        var username_result = await OnlineInfoAsync();

        var sid = GetSidFromCookie();
        Logger.Info("Auth", $"登录完成: username={username_result}, sid={sid}");

        return new LoginResult
        {
            Username = username_result,
            Sid = sid,
            Cookies = GetCookies()
        };
    }

    /// <summary>
    /// 从 Cookie 中提取 SID。
    /// </summary>
    private string GetSidFromCookie()
    {
        var uri = new Uri(_baseUrl);
        var cookies = _handler.CookieContainer.GetCookies(uri);
        var sidCookie = cookies["sid"];
        return sidCookie?.Value ?? "";
    }

    public void Dispose()
    {
        _client.Dispose();
        _handler.Dispose();
    }
}
