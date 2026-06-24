using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Fluent_Connector.Helpers;

namespace Fluent_Connector.Services;

/// <summary>
/// Manages Windows L2TP VPN connections through rasdial and PowerShell.
/// </summary>
public class L2tpService : IDisposable
{
    private readonly ProcessService _process;

    public event EventHandler<string>? OutputReceived;
    public event EventHandler? ProcessCompleted;

    public bool IsVpnAvailable { get; private set; }

    public L2tpService()
    {
        _process = new ProcessService();
        _process.OutputReceived += (_, e) => OutputReceived?.Invoke(this, e.Data);
        _process.ProcessExited += (_, _) => ProcessCompleted?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Checks if the VPN connection with the given name exists in Windows.
    /// </summary>
    public async Task<bool> CheckVpnExistsAsync(string vpnName)
    {
        var tcs = new TaskCompletionSource<bool>();

        var proc = new ProcessService();
        proc.OutputReceived += (_, e) =>
        {
            if (e.Data.Contains("Name") && e.Data.Contains(vpnName))
                tcs.TrySetResult(true);
        };
        proc.ProcessExited += (_, _) => tcs.TrySetResult(false);

        proc.Start("powershell", new[] { "-command", "Get-VpnConnection" });

        var result = await tcs.Task;
        proc.Dispose();
        return result;
    }

    /// <summary>
    /// Connects to the L2TP VPN using rasdial.
    /// </summary>
    public void Connect(string vpnName, string username, string password)
    {
        _process.Start("rasdial", new List<string>
        {
            vpnName, username, password
        });
    }

    /// <summary>
    /// Disconnects from the L2TP VPN using rasdial.
    /// </summary>
    public void Disconnect(string vpnName)
    {
        _process.Start("rasdial", new[] { vpnName, "/DISCONNECT" });
    }

    /// <summary>
    /// Creates an L2TP VPN entry via PowerShell (requires admin).
    /// Returns true if the creation started successfully.
    /// </summary>
    public bool CreateVpnEntry(string vpnName)
    {
        var args = $"-command \"Add-VpnConnection -Name '{vpnName}' -ServerAddress 'lns.zju.edu.cn' -TunnelType L2tp -EncryptionLevel Optional -AuthenticationMethod Chap,MSChapv2 -RememberCredential\"";
        return NativeMethods.RunAsAdmin("powershell", args);
    }

    /// <summary>
    /// Registers a registry fix for L2TP/IPsec (requires admin).
    /// </summary>
    public bool ApplyL2tpRegistryFix()
    {
        return NativeMethods.RunAsAdmin(
            "cmd.exe",
            "/c reg add \"HKLM\\System\\CurrentControlSet\\Services\\Rasman\\Parameters\" /v ProhibitIpSec /t REG_DWORD /d 0x1 /f"
        );
    }

    public void Stop() => _process.Stop();

    public void Dispose()
    {
        _process.Dispose();
        GC.SuppressFinalize(this);
    }
}
