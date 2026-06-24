using System.Linq;

namespace Fluent_Connector.Helpers;

/// <summary>
/// Manages Windows static routes (route add / delete) via admin-elevated netsh.
/// </summary>
internal static class StaticRouteHelper
{
    private const string RouteCmd = "cmd.exe";

    /// <summary>
    /// Adds the ZJU campus static route (10.0.0.0/8) via the specified gateway.
    /// Requires administrator privileges.
    /// </summary>
    public static bool AddZjuRoute(string gateway)
    {
        var escapedGw = gateway.Contains(' ') ? $"\"{gateway}\"" : gateway;
        return NativeMethods.RunAsAdmin(
            RouteCmd,
            $"/c route add 10.0.0.0 mask 255.0.0.0 {escapedGw} -p");
    }

    /// <summary>
    /// Deletes all ZJU campus static routes (10.x.x.x).
    /// Requires administrator privileges.
    /// </summary>
    public static bool DeleteZjuRoutes()
    {
        return NativeMethods.RunAsAdmin(
            RouteCmd,
            "/c route delete 10.*");
    }

    /// <summary>
    /// Creates the L2TP VPN entry for ZJU (lns.zju.edu.cn).
    /// Requires administrator privileges.
    /// </summary>
    public static bool CreateL2tpVpnEntry(string vpnName)
    {
        var escapedName = vpnName.Contains('\'') ? vpnName.Replace("'", "''") : vpnName;
        return NativeMethods.RunAsAdmin(
            "powershell",
            $"-command \"Add-VpnConnection -Name '{escapedName}' -ServerAddress 'lns.zju.edu.cn' -TunnelType L2tp -EncryptionLevel Optional -AuthenticationMethod Chap,MSChapv2 -RememberCredential -Force\"");
    }

    /// <summary>
    /// Applies the registry fix for L2TP/IPsec pass-through (requires admin).
    /// </summary>
    public static bool ApplyL2tpRegistryFix()
    {
        return NativeMethods.RunAsAdmin(
            "cmd.exe",
            "/c reg add \"HKLM\\System\\CurrentControlSet\\Services\\Rasman\\Parameters\" /v ProhibitIpSec /t REG_DWORD /d 0x1 /f"
        );
    }
}
