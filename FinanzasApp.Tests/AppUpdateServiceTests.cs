using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using FinanzasApp.Services;
using Xunit;

namespace FinanzasApp.Tests;

public class AppUpdateServiceTests : IDisposable
{
    private readonly string _tempDir;

    public AppUpdateServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FinanzasUpdateTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignorar bloqueo temporal
        }
    }

    [Fact]
    public void ParseSemanticVersion_Y_NormalizeGitHubRepo_FuncionanCorrectamente()
    {
        Assert.True(AppUpdateService.TryParseSemanticVersion("v1.2.3", out var v1));
        Assert.Equal(new Version(1, 2, 3), v1);

        Assert.True(AppUpdateService.TryParseSemanticVersion("2.0.1-beta.1", out var v2));
        Assert.Equal(new Version(2, 0, 1), v2);

        Assert.False(AppUpdateService.TryParseSemanticVersion("invalido", out _));

        Assert.Equal("miusuario/finanzas", AppUpdateService.NormalizeGitHubRepo("https://github.com/miusuario/finanzas.git"));
        Assert.Equal("miusuario/finanzas", AppUpdateService.NormalizeGitHubRepo("miusuario/finanzas/"));
        Assert.Equal("", AppUpdateService.NormalizeGitHubRepo("solo-una-palabra"));
    }

    [Fact]
    public async Task CheckForUpdates_DetectaNuevaVersionDesdeGitHubReleases()
    {
        var json = """
        {
          "tag_name": "v1.3.0",
          "name": "Versión 1.3.0 — Mejoras de reportes",
          "body": "- Nuevo gráfico\n- Correcciones de velocidad",
          "html_url": "https://github.com/demo/finanzas/releases/tag/v1.3.0",
          "assets": [
            {
              "name": "FinanzasApp_Windows_Portable.zip",
              "browser_download_url": "https://github.com/demo/finanzas/releases/download/v1.3.0/FinanzasApp_Windows_Portable.zip"
            },
            {
              "name": "FinanzasApp_Windows_Portable.zip.sha256",
              "browser_download_url": "https://github.com/demo/finanzas/releases/download/v1.3.0/FinanzasApp_Windows_Portable.zip.sha256"
            }
          ]
        }
        """;

        var handler = new FakeUpdateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });

        using var svc = new AppUpdateService(handler, new Version(1, 0, 0));
        var res = await svc.CheckForUpdatesAsync("demo/finanzas");

        Assert.True(res.Success);
        Assert.True(res.HasUpdate);
        Assert.NotNull(res.Update);
        Assert.Equal(new Version(1, 3, 0), res.Update!.LatestVersion);
        Assert.EndsWith("FinanzasApp_Windows_Portable.zip", res.Update.DownloadUrl);
        Assert.EndsWith(".sha256", res.Update.Sha256AssetUrl);

        // Si ya está en v1.3.0 no debe reportar actualización
        using var svcUpToDate = new AppUpdateService(handler, new Version(1, 3, 0));
        var resSame = await svcUpToDate.CheckForUpdatesAsync("demo/finanzas");
        Assert.True(resSame.Success);
        Assert.False(resSame.HasUpdate);
    }

    [Fact]
    public async Task DownloadAndVerifyUpdate_ValidaSha256YExtraeCorrectamente()
    {
        // Crear un ZIP válido con un FinanzasApp.exe simulado
        var srcDir = Path.Combine(_tempDir, "pkg_src");
        Directory.CreateDirectory(srcDir);
        File.WriteAllText(Path.Combine(srcDir, "FinanzasApp.exe"), "BINARIO_NUEVO_V1_1");
        var zipFile = Path.Combine(_tempDir, "pkg.zip");
        ZipFile.CreateFromDirectory(srcDir, zipFile);
        var zipBytes = File.ReadAllBytes(zipFile);
        var validSha = AppUpdateService.ComputeFileSha256(zipFile);

        var handler = new FakeUpdateHandler(req =>
        {
            var u = req.RequestUri!.ToString();
            if (u.EndsWith(".sha256"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{validSha}  FinanzasApp_Windows_Portable.zip") };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) };
        });

        using var svc = new AppUpdateService(handler, new Version(1, 0, 0));
        var info = new UpdateInfo
        {
            CurrentVersion = new Version(1, 0, 0),
            LatestVersion = new Version(1, 1, 0),
            AssetFileName = "FinanzasApp_Windows_Portable.zip",
            DownloadUrl = "https://example.test/FinanzasApp_Windows_Portable.zip",
            Sha256AssetUrl = "https://example.test/FinanzasApp_Windows_Portable.zip.sha256"
        };

        var extractedDir = await svc.DownloadAndVerifyUpdateAsync(info, Path.Combine(_tempDir, "ok_run"));
        Assert.True(File.Exists(Path.Combine(extractedDir, "FinanzasApp.exe")));

        // Probar rechazo cuando el SHA-256 no coincide (descarga corrupta)
        var badInfo = new UpdateInfo
        {
            CurrentVersion = new Version(1, 0, 0),
            LatestVersion = new Version(1, 1, 0),
            AssetFileName = "FinanzasApp_Windows_Portable.zip",
            DownloadUrl = "https://example.test/FinanzasApp_Windows_Portable.zip",
            ExpectedSha256 = new string('a', 64)
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.DownloadAndVerifyUpdateAsync(badInfo, Path.Combine(_tempDir, "bad_run")));
    }

    [Fact]
    public async Task CheckForUpdates_SinInternet_NoLanzaExcepcion()
    {
        var handler = new FakeUpdateHandler(_ => throw new HttpRequestException("Sin red"));
        using var svc = new AppUpdateService(handler, new Version(1, 0, 0));

        var res = await svc.CheckForUpdatesAsync("demo/finanzas");
        Assert.False(res.Success);
        Assert.True(res.IsOffline);
        Assert.False(res.HasUpdate);
    }

    private sealed class FakeUpdateHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
