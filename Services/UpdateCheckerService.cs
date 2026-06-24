using System;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace Fluent_Connector.Services;

/// <summary>
/// Checks for application updates against the GitHub releases API.
/// </summary>
public class UpdateCheckerService
{
    private const string ReleasesApi = "https://api.github.com/repos/Mythologyli/zju-connect/releases/latest";
    private const string DownloadUrl = "https://github.com/Mythologyli/zju-connect/releases/latest";
    private static readonly HttpClient _http = new();

    static UpdateCheckerService()
    {
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "FluentConnector");
        _http.Timeout = TimeSpan.FromSeconds(5);
    }

    /// <summary>
    /// Checks GitHub for the latest release and returns update info.
    /// Returns null if the check fails or no update is available.
    /// </summary>
    public async Task<UpdateInfo?> CheckAsync()
    {
        try
        {
            var response = await _http.GetStringAsync(ReleasesApi);
            var doc = JsonDocument.Parse(response);
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var body = doc.RootElement.GetProperty("body").GetString() ?? "";

            // Parse version from tag (e.g. "v1.2.3" -> 1.2.3)
            var versionStr = tag.TrimStart('v', 'V');
            if (!Version.TryParse(versionStr, out var latestVersion))
                return null;

            var currentVersion = Assembly.GetExecutingAssembly().GetName().Version;
            if (currentVersion == null)
                return null;

            // Compare: GitHub version > local version
            if (latestVersion <= currentVersion)
                return null;

            // Truncate release notes to first ~300 chars
            var notes = body.Length > 300 ? body[..300] + "..." : body;

            return new UpdateInfo
            {
                LatestVersion = tag,
                CurrentVersion = currentVersion.ToString(),
                ReleaseNotes = notes,
                DownloadUrl = DownloadUrl
            };
        }
        catch
        {
            return null; // Silently fail on network errors
        }
    }
}

/// <summary>
/// Information about an available update.
/// </summary>
public class UpdateInfo
{
    public string LatestVersion { get; set; } = "";
    public string CurrentVersion { get; set; } = "";
    public string ReleaseNotes { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
}
