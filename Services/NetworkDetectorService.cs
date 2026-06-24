using System;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Fluent_Connector.Helpers;
using Fluent_Connector.Models;

namespace Fluent_Connector.Services;

/// <summary>
/// Detects the current network environment (ZJU network, DNS, proxy, etc.).
/// </summary>
public class NetworkDetectorService
{
    /// <summary>
    /// Runs full network detection asynchronously.
    /// </summary>
    public async Task<NetworkDetectResult> DetectAsync()
    {
        var result = new NetworkDetectResult();

        // Check default DNS resolution for ZJU
        result.IsDefaultDnsAvailable = await CheckDnsResolution("dns1.zju.edu.cn");
        if (result.IsDefaultDnsAvailable)
        {
            result.IsZjuNet = true;
            result.IsZjuDnsCorrect = true;
        }

        // If default DNS fails, try ZJU's internal DNS
        if (!result.IsZjuNet)
        {
            result.IsZjuNet = await CheckDnsResolution("dns1.zju.edu.cn", "10.10.0.21");
        }

        // Check WLAN interfaces
        await CheckWlanInterfaces(result);

        // Check LAN
        await CheckLanInterfaces(result);

        // Check internet connectivity
        result.IsInternetAvailable = await PingHostAsync("223.5.5.5");

        // Check system proxy
        result.IsProxyEnabled = CheckSystemProxy();

        return result;
    }

    private static async Task<bool> CheckDnsResolution(string hostname, string? dnsServer = null)
    {
        try
        {
            if (dnsServer != null)
            {
                // Use specific DNS server via nslookup process
                var tcs = new TaskCompletionSource<bool>();
                var proc = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = "nslookup",
                        Arguments = $"{hostname} {dnsServer}",
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        CreateNoWindow = true,
                    }
                };

                proc.Start();
                var output = await proc.StandardOutput.ReadToEndAsync();
                await proc.WaitForExitAsync();
                return !output.Contains("timed out") && output.Contains("Address:");
            }

            // Use system default DNS
            var addresses = await Dns.GetHostAddressesAsync(hostname);
            return addresses.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task CheckWlanInterfaces(NetworkDetectResult result)
    {
        try
        {
            var tcs = new TaskCompletionSource<bool>();
            var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "netsh",
                    Arguments = "wlan show interfaces",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                }
            };

            proc.Start();
            var output = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();

            if (output.Contains("ZJUWLAN"))
            {
                if (output.Contains("ZJUWLAN-Secure"))
                    result.IsZjuWlanSecure = true;
                else
                    result.IsZjuWlan = true;
            }
        }
        catch { }
    }

    private static async Task CheckLanInterfaces(NetworkDetectResult result)
    {
        try
        {
            var tcs = new TaskCompletionSource<bool>();
            var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "netsh",
                    Arguments = "interface ipv4 show addresses",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = System.Text.Encoding.UTF8,
                }
            };

            proc.Start();
            var output = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();

            // Parse for Ethernet interfaces with 10.x.x.x IP and gateway
            var lines = output.Split('\n');
            bool waitForIp = false;
            bool waitForGateway = false;
            string? ip = null;

            foreach (var line in lines)
            {
                if (line.Contains("以太网") || line.Contains("有线") || line.Contains("Ethernet"))
                {
                    waitForIp = true;
                    continue;
                }

                if ((line.Contains("IP 地址") || line.Contains("IP Address")) && waitForIp)
                {
                    var parts = line.Split(':');
                    if (parts.Length > 1)
                    {
                        ip = parts[1].Trim();
                        if (ip.StartsWith("10."))
                            waitForGateway = true;
                    }
                    waitForIp = false;
                    continue;
                }

                if ((line.Contains("默认网关") || line.Contains("Default Gateway")) && waitForGateway)
                {
                    var parts = line.Split(':');
                    if (parts.Length > 1)
                    {
                        var gw = parts[1].Trim();
                        if (gw.StartsWith("10."))
                        {
                            result.IsZjuLan = true;
                            result.ZjuLanGateway = gw;
                            return;
                        }
                    }
                    waitForGateway = false;
                }
            }
        }
        catch { }
    }

    private static async Task<bool> PingHostAsync(string ip)
    {
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            var reply = await ping.SendPingAsync(ip, 1000);
            return reply.Status == IPStatus.Success;
        }
        catch
        {
            return false;
        }
    }

    private static bool CheckSystemProxy()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key == null) return false;
            var val = key.GetValue("ProxyEnable", 0);
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }
}
