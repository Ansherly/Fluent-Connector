using System;
using Fluent_Connector.Helpers;

namespace Fluent_Connector.Services;

/// <summary>
/// Manages Windows system proxy configuration (WinINET).
/// </summary>
public class ProxyService
{
    private const string ProxyBypass =
        "localhost;127.*;172.16.*;172.17.*;172.18.*;172.19.*;" +
        "172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;" +
        "172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;<local>";

    /// <summary>
    /// True if the system proxy is currently set by this application.
    /// </summary>
    public bool IsProxySet { get; private set; }

    /// <summary>
    /// Sets the system HTTP proxy to 127.0.0.1:{port}.
    /// </summary>
    public void SetProxy(int httpPort)
    {
        NativeMethods.SetProxyForAllConnections(
            $"127.0.0.1:{httpPort}",
            ProxyBypass
        );
        IsProxySet = true;
    }

    /// <summary>
    /// Clears the system proxy configuration.
    /// </summary>
    public void ClearProxy()
    {
        NativeMethods.SetProxyForAllConnections("", "");
        IsProxySet = false;
    }
}
