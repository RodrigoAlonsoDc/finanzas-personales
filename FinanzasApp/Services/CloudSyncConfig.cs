using System.IO;
using System.Text.Json;

namespace FinanzasApp.Services;

public class CloudSyncConfig
{
    public string ServerUrl { get; set; } = string.Empty;
    public int UserId { get; set; }
    public string Usuario { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Rol { get; set; } = "user";
    public string Token { get; set; } = string.Empty;
    public bool AutoSyncEnabled { get; set; } = true;
    public string? LastSyncUtc { get; set; }
    public string GitHubRepo { get; set; } = string.Empty;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ServerUrl) && !string.IsNullOrWhiteSpace(Token);

    public static string NormalizeBaseUrl(string rawUrl)
    {
        var url = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(url)) return string.Empty;

        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "https://" + url;
        }

        if (url.EndsWith("/api.php", StringComparison.OrdinalIgnoreCase))
        {
            url = url[..^"/api.php".Length];
        }

        return url.TrimEnd('/');
    }

    public static string BuildApiEndpoint(string rawUrl)
    {
        var baseUrl = NormalizeBaseUrl(rawUrl);
        return string.IsNullOrEmpty(baseUrl) ? string.Empty : $"{baseUrl}/api.php";
    }

    public static CloudSyncConfig Load(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return new CloudSyncConfig();
            var json = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize<CloudSyncConfig>(json) ?? new CloudSyncConfig();
        }
        catch
        {
            return new CloudSyncConfig();
        }
    }

    public void Save(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filePath, json);
    }
}
