using Microsoft.Win32;
using System;
using System.IO;
using System.Text.Json;
using Windows.Storage;
using Fluent_Connector.Models;

namespace Fluent_Connector.Services;

/// <summary>
/// Manages application configuration persistence using JSON file storage.
/// </summary>
public class SettingsService
{
    private const string ConfigFileName = "config.json";
    private AppConfig? _config;
    private readonly string _configPath;

    public AppConfig Config => _config ??= Load();

    public SettingsService()
    {
        _configPath = Path.Combine(
            ApplicationData.Current.LocalFolder.Path,
            ConfigFileName
        );
    }

    /// <summary>
    /// Loads configuration from local storage, creating defaults if not found.
    /// </summary>
    public AppConfig Load()
    {
        try
        {
            if (File.Exists(_configPath))
            {
                var json = File.ReadAllText(_configPath);
                var config = JsonSerializer.Deserialize<AppConfig>(json);
                if (config != null)
                {
                    UpgradeSettings(config);
                    return config;
                }
            }
        }
        catch { }

        return new AppConfig();
    }

    /// <summary>
    /// Saves configuration to local storage.
    /// </summary>
    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_configPath, json);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to save config: {ex.Message}");
        }
    }

    /// <summary>
    /// Handles settings migration from older versions.
    /// </summary>
    private static void UpgradeSettings(AppConfig config)
    {
        if (config.ConfigVersion >= 2) return;

        // Auto-start migration
        if (config.AutoStart)
        {
            SetAutoStart(true);
        }

        config.ConfigVersion = 2;
    }

    /// <summary>
    /// Sets or removes the application from Windows startup via registry.
    /// </summary>
    public static void SetAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) return;

            if (enable)
            {
                var appPath = $"\"{Environment.ProcessPath?.Replace('/', '\\')}\" -s";
                key.SetValue("FluentConnector", appPath);
            }
            else
            {
                if (key.GetValue("FluentConnector") != null)
                    key.DeleteValue("FluentConnector");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to set auto-start: {ex.Message}");
        }
    }
}
