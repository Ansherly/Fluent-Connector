using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fluent_Connector.Helpers;

namespace Fluent_Connector.Services;

/// <summary>
/// Manages the weblogin.exe process for ZJU web authentication login/logout.
/// </summary>
public class WebLoginService : IDisposable
{
    private readonly ProcessService _process;

    public event EventHandler<string>? OutputReceived;
    public event EventHandler? ProcessCompleted;

    public WebLoginService()
    {
        _process = new ProcessService();
        _process.OutputReceived += (_, e) => OutputReceived?.Invoke(this, e.Data);
        _process.ProcessExited += OnProcessExited;
    }

    /// <summary>
    /// Performs web login with the given credentials.
    /// </summary>
    public void Login(string username, string password, string interfaceName, string url)
    {
        var ip = interfaceName == "默认" ? "default" : interfaceName;

        _process.Start("weblogin.exe", new List<string>
        {
            "login", "-u", username, "-p", password, "-i", ip, "--url", url
        });
    }

    /// <summary>
    /// Performs web logout.
    /// </summary>
    public void Logout(string username, string interfaceName, string url)
    {
        var ip = interfaceName == "默认" ? "default" : interfaceName;

        _process.Start("weblogin.exe", new List<string>
        {
            "logout", "-u", username, "-i", ip, "--url", url
        });
    }

    public void Stop() => _process.Stop();

    private void OnProcessExited(object? sender, EventArgs e)
    {
        ProcessCompleted?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        _process.Dispose();
        GC.SuppressFinalize(this);
    }
}
