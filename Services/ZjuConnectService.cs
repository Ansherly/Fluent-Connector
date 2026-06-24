using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Fluent_Connector.Models;

namespace Fluent_Connector.Services;

/// <summary>
/// Manages the zju-connect.exe process lifecycle and handles interactive prompts
/// (SMS code, captcha, rand code) during RVPN authentication.
/// </summary>
public class ZjuConnectService : IDisposable
{
    private readonly ProcessService _process;
    private bool _connectedFired;

    public event EventHandler<string>? OutputReceived;
    public event EventHandler? LoginFailed;
    public event EventHandler? AccessDenied;
    public event EventHandler? SmsCodeRequired;
    public event EventHandler? GraphCheckCodeRequired;
    public event EventHandler? RandCodeRequired;
    public event EventHandler? Connected;
    public event EventHandler? ProcessFinished;

    public bool IsRunning => _process.IsRunning;

    public ZjuConnectService()
    {
        _process = new ProcessService();
        _process.OutputReceived += OnOutputReceived;
        _process.ProcessExited += OnProcessExited;
    }

    /// <summary>
    /// Starts zju-connect.exe with the given configuration.
    /// </summary>
    public void Start(AppConfig config, bool tunMode, string loginDomain, string graphCodeFile, string clientDataFile)
    {
        _connectedFired = false;
        var args = new List<string>
        {
            "-protocol", config.Protocol.ToLower(),
            "-username", config.Username,
            "-password", config.Password,
            "-server", config.ServerAddress,
            "-port", config.ServerPort.ToString(),
            "-socks-bind", $"127.0.0.1:{config.Socks5Port}",
            "-http-bind", $"127.0.0.1:{config.HttpPort}",
        };

        if (!config.MultiLine)
            args.Add("-disable-multi-line");

        if (config.ProxyAll)
            args.Add("-proxy-all");

        if (tunMode)
        {
            args.Add("-tun-mode");
            if (config.HijackDns)
            {
                args.Add("-dns-hijack");
                args.Add("-fake-ip");
            }
            if (config.AddRoute)
                args.Add("-add-route");
        }

        if (config.DebugMode)
            args.Add("-debug-dump");

        // Port forwarding
        if (!string.IsNullOrEmpty(config.TcpPortForwarding))
        {
            args.Add("-tcp-port-forwarding");
            args.Add(config.TcpPortForwarding);
        }
        if (!string.IsNullOrEmpty(config.UdpPortForwarding))
        {
            args.Add("-udp-port-forwarding");
            args.Add(config.UdpPortForwarding);
        }

        // Auth-related
        if (!string.IsNullOrEmpty(clientDataFile))
        {
            args.Add("-client-data-file");
            args.Add(clientDataFile);
        }
        if (!string.IsNullOrEmpty(graphCodeFile))
        {
            args.Add("-graph-code-file");
            args.Add(graphCodeFile);
        }
        if (!string.IsNullOrEmpty(loginDomain))
        {
            args.Add("-login-domain");
            args.Add(loginDomain);
        }

        _process.Start("zju-connect.exe", args);

        System.Diagnostics.Debug.WriteLine("[zju-connect] Started with args: " +
            string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
    }

    /// <summary>
    /// Sends input to the zju-connect process (e.g., SMS code, captcha JSON, rand code).
    /// </summary>
    public void SendInput(string input)
    {
        _process.WriteLine(input);
    }

    /// <summary>
    /// Stops zju-connect.exe.
    /// </summary>
    public void Stop()
    {
        _process.Stop();
    }

    private void OnOutputReceived(object? sender, ProcessOutputEventArgs e)
    {
        // Forward raw output
        OutputReceived?.Invoke(this, e.Data);

        // Diagnostic: log every output line for debugging
        System.Diagnostics.Debug.WriteLine($"[zju-connect] {(e.IsError ? "[stderr]" : "[stdout]")} {e.Data}");

        if (e.Data.Contains("Login FAILED") || e.Data.Contains("too many login failures"))
        {
            System.Diagnostics.Debug.WriteLine("[zju-connect] → LoginFailed event");
            LoginFailed?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Data.Contains("Access is denied."))
        {
            System.Diagnostics.Debug.WriteLine("[zju-connect] → AccessDenied event");
            AccessDenied?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Data.Contains("Please enter the SMS verification code: "))
        {
            System.Diagnostics.Debug.WriteLine("[zju-connect] → SmsCodeRequired event");
            SmsCodeRequired?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Data.Contains("Please enter the graph check code JSON: "))
        {
            System.Diagnostics.Debug.WriteLine("[zju-connect] → GraphCheckCodeRequired event");
            GraphCheckCodeRequired?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Data.Contains("Please enter rand code: "))
        {
            System.Diagnostics.Debug.WriteLine("[zju-connect] → RandCodeRequired event");
            RandCodeRequired?.Invoke(this, EventArgs.Empty);
        }
        else if (!_connectedFired && IsConnectedOutput(e.Data))
        {
            System.Diagnostics.Debug.WriteLine("[zju-connect] → Connected event (matched output)");
            _connectedFired = true;
            Connected?.Invoke(this, EventArgs.Empty);
        }
        else if (!_connectedFired)
        {
            System.Diagnostics.Debug.WriteLine("[zju-connect] → output received, no event match");
        }
    }

    /// <summary>
    /// Detects whether the output line indicates zju-connect has successfully
    /// established the tunnel and is ready to proxy traffic.
    ///
    /// zju-connect uses Go's standard log package (output to stdout via log.SetOutput(os.Stdout))
    /// with LstdFlags format: "2009/01/23 01:23:23 message"
    /// Key success messages from main.go and services:
    ///   "VPN client started"         — main login+tunnel established
    ///   "SOCKS5 server listening on" — SOCKS5 proxy ready
    ///   "HTTP server listening on"   — HTTP proxy ready
    ///   "KeepAlive: OK, status"      — keepalive service running
    /// </summary>
    private static bool IsConnectedOutput(string data)
    {
        var lower = data.ToLowerInvariant();
        return lower.Contains("vpn client started")
            || lower.Contains("socks5")
            || lower.Contains("listening on")
            || lower.Contains("keepalive")
            || (lower.Contains("http server") && lower.Contains("listening"));
    }

    private void OnProcessExited(object? sender, EventArgs e)
    {
        ProcessFinished?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _process.Dispose();
        GC.SuppressFinalize(this);
    }
}
