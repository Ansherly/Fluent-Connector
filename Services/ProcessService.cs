using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Fluent_Connector.Helpers;

namespace Fluent_Connector.Services;

/// <summary>
/// Event args for process output data.
/// </summary>
public class ProcessOutputEventArgs : EventArgs
{
    public string Data { get; }
    public bool IsError { get; }
    public ProcessOutputEventArgs(string data, bool isError = false)
    {
        Data = data;
        IsError = isError;
    }
}

/// <summary>
/// Manages a child process lifecycle: start, stop, stdin write, stdout read.
/// Replaces Qt's QProcess-based approach.
/// </summary>
public class ProcessService : IDisposable
{
    private Process? _process;
    private bool _disposed;

    /// <summary>
    /// Fired when the process produces stdout or stderr output.
    /// </summary>
    public event EventHandler<ProcessOutputEventArgs>? OutputReceived;

    /// <summary>
    /// Fired when the process exits.
    /// </summary>
    public event EventHandler? ProcessExited;

    /// <summary>
    /// Whether the process is currently running.
    /// </summary>
    public bool IsRunning => _process is { HasExited: false };

    /// <summary>
    /// Base directory for resolving bundled executables.
    /// Defaults to the application's base directory.
    /// </summary>
    public static string BasePath { get; set; } = AppDomain.CurrentDomain.BaseDirectory;

    /// <summary>
    /// Starts the specified executable with arguments.
    /// If <paramref name="fileName"/> is a relative path, it is first looked up
    /// in <see cref="BasePath"/> (for bundled exes like zju-connect.exe);
    /// if not found there, it's passed through as-is so the OS resolves via PATH
    /// (for system commands like rasdial, powershell).
    /// </summary>
    public void Start(string fileName, IEnumerable<string>? args = null)
    {
        Stop();

        // Resolve: check BasePath and its subdirectories for bundled executables,
        // fall back to PATH resolution for system commands.
        if (!Path.IsPathRooted(fileName))
        {
            var dirs = new List<string> { BasePath };

            // In AppX debug mode, BasePath points to AppX\ subfolder,
            // so also check the parent (build output root).
            var parent = Path.GetDirectoryName(BasePath.TrimEnd('\\', '/'));
            if (parent != null && parent != BasePath)
                dirs.Add(parent);

            string? found = null;
            foreach (var dir in dirs)
            {
                // Try direct path (flattened copy)
                var direct = Path.Combine(dir, fileName);
                if (File.Exists(direct)) { found = direct; break; }

                // Try External\ subdirectory (PreserveNewest keeps structure)
                var external = Path.Combine(dir, "External", fileName);
                if (File.Exists(external)) { found = external; break; }
            }

            if (found != null)
                fileName = found;
        }

        System.Diagnostics.Debug.WriteLine($"[ProcessService] Starting: {fileName}");
        var workingDir = Path.IsPathRooted(fileName)
            ? Path.GetDirectoryName(fileName)
            : BasePath;
        System.Diagnostics.Debug.WriteLine($"[ProcessService] WorkingDir: {workingDir}");

        _process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true,
                StandardOutputEncoding = null, // raw bytes
                StandardErrorEncoding = null,
            }
        };

        if (args != null)
        {
            foreach (var arg in args)
                _process.StartInfo.ArgumentList.Add(arg);
        }

        _process.EnableRaisingEvents = true;

        _process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null)
                OutputReceived?.Invoke(this, new ProcessOutputEventArgs(e.Data));
        };

        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
                OutputReceived?.Invoke(this, new ProcessOutputEventArgs(e.Data, isError: true));
        };

        _process.Exited += (_, _) =>
        {
            System.Diagnostics.Debug.WriteLine($"[ProcessService] Exited PID: {_process?.Id}, code: {_process?.ExitCode}");
            ProcessExited?.Invoke(this, EventArgs.Empty);
        };

        if (!_process.Start())
        {
            System.Diagnostics.Debug.WriteLine("[ProcessService] FAILED to start process");
            return;
        }
        System.Diagnostics.Debug.WriteLine($"[ProcessService] Started PID: {_process.Id}");

        // Use standard async line-based reading (reliable in all environments including AppX)
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    /// <summary>
    /// Writes a line to the process's stdin.
    /// </summary>
    public void WriteLine(string line)
    {
        if (_process is { HasExited: false })
        {
            var bytes = ConsoleEncoding.GetBytes(line + "\n");
            _process.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
            _process.StandardInput.BaseStream.Flush();
        }
    }

    /// <summary>
    /// Stops the process gracefully (terminate -> wait -> kill).
    /// </summary>
    public void Stop()
    {
        if (_process == null) return;

        try
        {
            if (!_process.HasExited)
            {
                _process.StandardInput.BaseStream.Close();
                if (_process.CloseMainWindow())
                {
                    _process.WaitForExit(1000);
                }

                if (!_process.HasExited)
                    _process.Kill(entireProcessTree: true);

                _process.WaitForExit(2000);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Error stopping process: {ex.Message}");
        }
        finally
        {
            _process.Dispose();
            _process = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        GC.SuppressFinalize(this);
    }
}
