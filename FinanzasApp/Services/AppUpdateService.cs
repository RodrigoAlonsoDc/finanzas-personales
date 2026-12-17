using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FinanzasApp.Services;

public class UpdateInfo
{
    public Version CurrentVersion { get; set; } = new(1, 0, 0);
    public Version LatestVersion { get; set; } = new(1, 0, 0);
    public string TagName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string ReleaseNotes { get; set; } = string.Empty;
    public string ReleasePageUrl { get; set; } = string.Empty;
    public string DownloadUrl { get; set; } = string.Empty;
    public string AssetFileName { get; set; } = string.Empty;
    public string? Sha256AssetUrl { get; set; }
    public string? ExpectedSha256 { get; set; }

    public bool HasUpdate => LatestVersion > CurrentVersion && !string.IsNullOrWhiteSpace(DownloadUrl);
}

public class UpdateCheckResult
{
    public bool Success { get; set; }
    public bool IsConfigured { get; set; } = true;
    public bool IsOffline { get; set; }
    public UpdateInfo? Update { get; set; }
    public string Message { get; set; } = string.Empty;

    public bool HasUpdate => Success && Update is { HasUpdate: true };
}

public class AppUpdateService : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private static readonly Regex Sha256Regex = new(@"\b([a-fA-F0-9]{64})\b", RegexOptions.Compiled);

    public Version CurrentVersion { get; }

    public AppUpdateService(HttpMessageHandler? customHandler = null, Version? currentVersionOverride = null)
    {
        CurrentVersion = currentVersionOverride ?? GetInstalledVersion();
        _http = customHandler != null
            ? new HttpClient(customHandler, disposeHandler: false)
            : new HttpClient();
        _ownsHttp = true;
        _http.Timeout = TimeSpan.FromSeconds(20);
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", $"FinanzasApp-Updater/{CurrentVersion}");
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");
    }

    public static Version GetInstalledVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var infoAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParseSemanticVersion(infoAttr, out var parsed))
            return parsed;

        var v = asm.GetName().Version;
        return v != null ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(1, 0, 0);
    }

    public static string GetEmbeddedGitHubRepo()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var attr = asm.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "GitHubUpdateRepo", StringComparison.OrdinalIgnoreCase));
        return NormalizeGitHubRepo(attr?.Value);
    }

    public static string ResolveGitHubRepo(CloudSyncConfig? config)
    {
        var fromConfig = NormalizeGitHubRepo(config?.GitHubRepo);
        return !string.IsNullOrWhiteSpace(fromConfig) ? fromConfig : GetEmbeddedGitHubRepo();
    }

    public static string NormalizeGitHubRepo(string? raw)
    {
        var txt = (raw ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(txt)) return string.Empty;

        txt = txt.Replace("https://github.com/", "", StringComparison.OrdinalIgnoreCase)
                 .Replace("http://github.com/", "", StringComparison.OrdinalIgnoreCase)
                 .Replace("github.com/", "", StringComparison.OrdinalIgnoreCase)
                 .Trim('/');

        if (txt.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            txt = txt[..^4];

        var parts = txt.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 ? $"{parts[0]}/{parts[1]}" : string.Empty;
    }

    public static bool TryParseSemanticVersion(string? raw, out Version version)
    {
        version = new Version(1, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var clean = raw.Trim();
        if (clean.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            clean = clean[1..];

        // Cortar sufijos como -beta, +commit
        var cutIdx = clean.IndexOfAny(['-', '+']);
        if (cutIdx >= 0)
            clean = clean[..cutIdx];

        var parts = clean.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        if (!int.TryParse(parts[0], out var maj) || !int.TryParse(parts[1], out var min))
            return false;

        var patch = parts.Length >= 3 && int.TryParse(parts[2], out var p) ? p : 0;
        version = new Version(maj, min, patch);
        return true;
    }

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(string? gitHubRepo, CancellationToken ct = default)
    {
        var repo = NormalizeGitHubRepo(gitHubRepo);
        if (string.IsNullOrWhiteSpace(repo))
        {
            return new UpdateCheckResult
            {
                Success = false,
                IsConfigured = false,
                Message = "Configura tu repositorio de GitHub (usuario/repositorio) para recibir actualizaciones."
            };
        }

        var url = $"https://api.github.com/repos/{repo}/releases/latest";

        try
        {
            using var res = await _http.GetAsync(url, ct);
            if ((int)res.StatusCode == 404)
            {
                return new UpdateCheckResult
                {
                    Success = true,
                    Message = $"Aún no hay releases publicados en GitHub ({repo})."
                };
            }

            if (!res.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    Message = $"No se pudo consultar GitHub Releases (HTTP {(int)res.StatusCode})."
                };
            }

            var raw = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tProp) ? tProp.GetString() ?? "" : "";
            if (!TryParseSemanticVersion(tag, out var latestVersion))
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    Message = $"Versión no reconocida en GitHub Release ('{tag}')."
                };
            }

            var title = root.TryGetProperty("name", out var nProp) ? nProp.GetString() ?? tag : tag;
            var body = root.TryGetProperty("body", out var bProp) ? bProp.GetString() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var hProp) ? hProp.GetString() ?? "" : "";

            string downloadUrl = "";
            string assetName = "";
            string? sha256AssetUrl = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var ad) ? ad.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl)) continue;

                    if (name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase))
                    {
                        sha256AssetUrl = dl;
                    }
                    else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        // Priorizar el paquete Windows portable
                        if (string.IsNullOrEmpty(downloadUrl) ||
                            name.Contains("Windows", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Portable", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("FinanzasApp", StringComparison.OrdinalIgnoreCase))
                        {
                            downloadUrl = dl;
                            assetName = name;
                        }
                    }
                }
            }

            // Buscar SHA-256 opcional en el cuerpo del release si no hay archivo .sha256
            string? expectedSha = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                var m = Sha256Regex.Match(body);
                if (m.Success)
                    expectedSha = m.Groups[1].Value.ToLowerInvariant();
            }

            var info = new UpdateInfo
            {
                CurrentVersion = CurrentVersion,
                LatestVersion = latestVersion,
                TagName = tag,
                Title = string.IsNullOrWhiteSpace(title) ? $"Versión {latestVersion}" : title,
                ReleaseNotes = string.IsNullOrWhiteSpace(body) ? "Mejoras generales y correcciones." : body.Trim(),
                ReleasePageUrl = htmlUrl,
                DownloadUrl = downloadUrl,
                AssetFileName = assetName,
                Sha256AssetUrl = sha256AssetUrl,
                ExpectedSha256 = expectedSha
            };

            if (info.LatestVersion <= CurrentVersion)
            {
                return new UpdateCheckResult
                {
                    Success = true,
                    Update = info,
                    Message = $"Ya tienes la última versión instalada (v{CurrentVersion})."
                };
            }

            if (string.IsNullOrWhiteSpace(info.DownloadUrl))
            {
                return new UpdateCheckResult
                {
                    Success = false,
                    Update = info,
                    Message = $"Se encontró v{info.LatestVersion} en GitHub, pero el release no tiene archivo .zip adjunto."
                };
            }

            return new UpdateCheckResult
            {
                Success = true,
                Update = info,
                Message = $"Nueva actualización disponible: v{info.LatestVersion}."
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return new UpdateCheckResult
            {
                Success = false,
                IsOffline = true,
                Message = "Sin conexión a internet para buscar actualizaciones."
            };
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult
            {
                Success = false,
                Message = $"Error al buscar actualizaciones: {ex.Message}"
            };
        }
    }

    public async Task<string> DownloadAndVerifyUpdateAsync(
        UpdateInfo info,
        string workDir,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(workDir);
        var zipPath = Path.Combine(workDir, string.IsNullOrWhiteSpace(info.AssetFileName) ? "update.zip" : info.AssetFileName);

        // 1) Si existe archivo .sha256 en el Release, descargarlo primero
        var expectedSha = info.ExpectedSha256;
        if (!string.IsNullOrWhiteSpace(info.Sha256AssetUrl))
        {
            var shaTxt = await _http.GetStringAsync(info.Sha256AssetUrl, ct);
            var m = Sha256Regex.Match(shaTxt);
            if (m.Success)
                expectedSha = m.Groups[1].Value.ToLowerInvariant();
        }

        // 2) Descargar ZIP con progreso
        using (var res = await _http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            res.EnsureSuccessStatusCode();
            var total = res.Content.Headers.ContentLength ?? -1L;

            await using var src = await res.Content.ReadAsStreamAsync(ct);
            await using var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long readTotal = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                readTotal += read;
                if (total > 0)
                    progress?.Report(Math.Min(100.0, (double)readTotal / total * 100.0));
            }
            progress?.Report(100.0);
        }

        // 3) Verificar SHA-256 si está disponible
        if (!string.IsNullOrWhiteSpace(expectedSha))
        {
            var actualSha = ComputeFileSha256(zipPath);
            if (!string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(zipPath);
                throw new InvalidOperationException("La verificación de seguridad SHA-256 falló. Descarga cancelada.");
            }
        }

        // 4) Extraer y validar que contenga FinanzasApp.exe
        var extractDir = Path.Combine(workDir, "extracted");
        if (Directory.Exists(extractDir)) Directory.Delete(extractDir, recursive: true);
        ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

        var exeFound = Directory.GetFiles(extractDir, "FinanzasApp.exe", SearchOption.AllDirectories).FirstOrDefault();
        if (exeFound == null)
        {
            throw new InvalidOperationException("El paquete descargado no contiene FinanzasApp.exe.");
        }

        return Path.GetDirectoryName(exeFound)!;
    }

    public static void LaunchUpdaterAndExit(string extractedSourceDir, string? targetInstallDir = null)
    {
        var installDir = (targetInstallDir ?? AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\', '/');
        var workRoot = Directory.GetParent(extractedSourceDir)?.FullName ?? Path.GetTempPath();
        var scriptPath = Path.Combine(workRoot, "apply_update.ps1");
        var currentPid = Environment.ProcessId;
        var exeTarget = Path.Combine(installDir, "FinanzasApp.exe");

        static string PsEsc(string s) => s.Replace("'", "''");

        // El script espera a que cierre la app, reemplaza SOLO los binarios e imagenes
        // (NUNCA toca finanzas.db ni sync_config.json) y vuelve a abrir FinanzasApp.exe
        var script = $@"
$ErrorActionPreference = 'SilentlyContinue'
$pidToWait = {currentPid}
for ($i = 0; $i -lt 30; $i++) {{
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 500
}}
Start-Sleep -Milliseconds 400

$src = '{PsEsc(extractedSourceDir)}'
$dst = '{PsEsc(installDir)}'
$preserve = @('finanzas.db', 'sync_config.json')

Get-ChildItem -Path $src -Force | ForEach-Object {{
    if ($preserve -notcontains $_.Name) {{
        Copy-Item -Path $_.FullName -Destination $dst -Recurse -Force
    }}
}}

Start-Process -FilePath '{PsEsc(exeTarget)}' -WorkingDirectory $dst
Start-Sleep -Seconds 2
Remove-Item -Path '{PsEsc(workRoot)}' -Recurse -Force -ErrorAction SilentlyContinue
";
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}
