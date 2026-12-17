using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using FinanzasApp.Data;
using FinanzasApp.Models;
using FinanzasApp.Services;
using Xunit;

namespace FinanzasApp.Tests;

public class CloudSyncServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly FinanceRepository _repo;
    private readonly string _configPath;

    public CloudSyncServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FinanzasSyncTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _repo = new FinanceRepository(Path.Combine(_tempDir, "test_sync.db"));
        _configPath = Path.Combine(_tempDir, "sync_config.json");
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
            // Ignorar bloqueo temporal en limpieza
        }
    }

    [Fact]
    public void NormalizeBaseUrl_Y_BuildApiEndpoint_FuncionanConMultiplesFormatos()
    {
        Assert.Equal("https://finanzas.mrmendz.com.pe", CloudSyncConfig.NormalizeBaseUrl("finanzas.mrmendz.com.pe"));
        Assert.Equal("https://finanzas.mrmendz.com.pe", CloudSyncConfig.NormalizeBaseUrl("https://finanzas.mrmendz.com.pe/"));
        Assert.Equal("https://finanzas.mrmendz.com.pe", CloudSyncConfig.NormalizeBaseUrl("https://finanzas.mrmendz.com.pe/api.php"));
        Assert.Equal("https://finanzas.mrmendz.com.pe/api.php", CloudSyncConfig.BuildApiEndpoint("finanzas.mrmendz.com.pe/"));
    }

    [Fact]
    public async Task RegisterYLogin_MultiUsuario_GuardaPerfilYToken()
    {
        var handler = new FakeApiHandler((req, body) =>
        {
            using var doc = JsonDocument.Parse(body ?? "{}");
            var q = req.RequestUri!.Query;

            if (q.Contains("action=register"))
            {
                var nombre = doc.RootElement.GetProperty("nombre").GetString();
                var email = doc.RootElement.GetProperty("email").GetString();
                var respJson = JsonSerializer.Serialize(new
                {
                    ok = true,
                    token = "tok_reg_1",
                    user = new { id = 1, nombre, email, rol = "admin" }
                });
                return JsonResp(HttpStatusCode.Created, respJson);
            }

            if (q.Contains("action=login"))
            {
                var email = doc.RootElement.GetProperty("email").GetString();
                var pass = doc.RootElement.GetProperty("password").GetString();
                if (email == "maria@demo.pe" && pass == "clave123")
                {
                    return JsonResp(HttpStatusCode.OK,
                        """{"ok":true,"token":"tok_login_2","user":{"id":2,"nombre":"María","email":"maria@demo.pe","rol":"user"}}""");
                }
                return JsonResp(HttpStatusCode.Unauthorized, """{"ok":false,"error":"Correo o contraseña incorrectos."}""");
            }

            return JsonResp(HttpStatusCode.NotFound, """{"ok":false}""");
        });

        using var svc = new CloudSyncService(_repo, _configPath, handler);

        var reg = await svc.RegisterAsync("finanzas.mrmendz.com.pe", "Carlos", "carlos@demo.pe", "secreto123");
        Assert.True(reg.Ok);
        Assert.Equal(1, svc.Config.UserId);
        Assert.Equal("Carlos", svc.Config.Usuario);
        Assert.Equal("admin", svc.Config.Rol);

        var bad = await svc.LoginAsync("finanzas.mrmendz.com.pe", "maria@demo.pe", "incorrecta");
        Assert.False(bad.Ok);

        var good = await svc.LoginAsync("finanzas.mrmendz.com.pe", "maria@demo.pe", "clave123");
        Assert.True(good.Ok);
        Assert.Equal(2, svc.Config.UserId);
        Assert.Equal("María", svc.Config.Usuario);
        Assert.Equal("maria@demo.pe", svc.Config.Email);

        var reloaded = CloudSyncConfig.Load(_configPath);
        Assert.Equal("tok_login_2", reloaded.Token);
        Assert.Equal(2, reloaded.UserId);
    }

    [Fact]
    public async Task ColaOffline_RemapeaIdTemporalYReemplazaConEstadoServidor()
    {
        var handler = new FakeApiHandler((req, body) =>
        {
            var q = req.RequestUri!.Query;

            if (q.Contains("action=login"))
                return JsonResp(HttpStatusCode.OK, """{"ok":true,"token":"tok_ok","user":{"id":1,"nombre":"Jhon","email":"jhon@demo.pe","rol":"admin"}}""");

            if (req.Method == HttpMethod.Post && q.Contains("action=cuentas"))
                return JsonResp(HttpStatusCode.Created, """{"ok":true,"id":99}""");

            if (req.Method == HttpMethod.Post && q.Contains("action=pago_cuenta"))
            {
                using var d = JsonDocument.Parse(body!);
                Assert.Equal(99, d.RootElement.GetProperty("cuenta_id").GetInt32());
                return JsonResp(HttpStatusCode.OK, """{"ok":true}""");
            }

            if (req.Method == HttpMethod.Put && q.Contains("action=cuentas"))
            {
                using var d = JsonDocument.Parse(body!);
                Assert.Equal(99, d.RootElement.GetProperty("id").GetInt32());
                return JsonResp(HttpStatusCode.OK, """{"ok":true}""");
            }

            if (req.Method == HttpMethod.Get && q.Contains("action=ingresos"))
                return JsonResp(HttpStatusCode.OK, """{"ok":true,"items":[{"id":10,"fecha":"2026-12-14","concepto":"Desde Celular","categoria":"Sueldo","monto":1200.5,"notas":""}]}""");

            if (req.Method == HttpMethod.Get && q.Contains("action=gastos"))
                return JsonResp(HttpStatusCode.OK, """{"ok":true,"items":[{"id":20,"fecha":"2026-12-14","categoria":"Pasajes","descripcion":"Metro","monto":4.5,"es_fuga":true}]}""");

            if (req.Method == HttpMethod.Get && q.Contains("action=cuentas"))
                return JsonResp(HttpStatusCode.OK, """{"ok":true,"cuentas":[{"id":99,"tipo_acreedor":"Entidad","acreedor":"BCP Editado","descripcion":"Prestamo","monto_original":500,"tasa_interes":5,"fecha_inicio":"2026-12-14","fecha_vencimiento":"2027-01-14","plazo_cuotas":2,"cuotas_pagadas":1,"capital_pagado":250,"interes_pagado":15,"estado":"Parcial"}],"pagos":[{"id":501,"cuenta_id":99,"acreedor":"BCP Editado","fecha":"2026-12-14","monto_capital":250,"monto_interes":15,"notas":"Cuota 1"}]}""");

            if (req.Method == HttpMethod.Get && q.Contains("action=presupuestos"))
                return JsonResp(HttpStatusCode.OK, """{"ok":true,"presupuestos":{"Pasajes":80,"Meta de Ahorro":500}}""");

            return JsonResp(HttpStatusCode.NotFound, """{"ok":false,"error":"not found"}""");
        });

        using var svc = new CloudSyncService(_repo, _configPath, handler);
        await svc.LoginAsync("https://finanzas.mrmendz.com.pe", "jhon@demo.pe", "clave123");

        var cuenta = new CuentaPendiente
        {
            TipoAcreedor = "Entidad",
            Acreedor = "BCP",
            Descripcion = "Prestamo",
            MontoOriginal = 500m,
            TasaInteres = 5m,
            FechaInicio = "2026-12-14",
            FechaVencimiento = "2027-01-14",
            PlazoCuotas = 2
        };
        var localId = _repo.AgregarCuenta(cuenta, 0m);
        svc.EncolarAgregarCuenta(localId, cuenta, 0m);

        _repo.RegistrarPagoCuenta(localId, "2026-12-14", 250m, 15m, true, "Cuota 1");
        svc.EncolarPagoCuenta(localId, "2026-12-14", 250m, 15m, true, "Cuota 1", null);

        cuenta.Id = localId;
        cuenta.Acreedor = "BCP Editado";
        _repo.ActualizarCuenta(cuenta);
        svc.EncolarActualizarCuenta(cuenta);

        Assert.Equal(3, svc.Pendientes);

        var res = await svc.SincronizarAsync();
        Assert.True(res.Success);
        Assert.Equal(3, res.UploadedCount);
        Assert.Equal(0, svc.Pendientes);

        var ingresos = _repo.ListarIngresos();
        Assert.Single(ingresos);
        Assert.Equal("Desde Celular", ingresos[0].Concepto);
        Assert.Equal(1200.50m, ingresos[0].Monto);

        var cuentas = _repo.ListarCuentas();
        Assert.Single(cuentas);
        Assert.Equal(99, cuentas[0].Id);
        Assert.Equal("BCP Editado", cuentas[0].Acreedor);
    }

    [Fact]
    public async Task ErrorDeRedYAuth401_ConservanLaColaOfflineIntacta()
    {
        var mode = "login";
        var handler = new FakeApiHandler((_, _) =>
        {
            if (mode == "login")
                return JsonResp(HttpStatusCode.OK, """{"ok":true,"token":"tok_1","user":{"id":1,"nombre":"Test","email":"test@demo.pe","rol":"user"}}""");
            if (mode == "offline")
                throw new HttpRequestException("Sin red");
            if (mode == "401")
                return JsonResp(HttpStatusCode.Unauthorized, """{"ok":false,"error":"Token vencido"}""");
            return JsonResp(HttpStatusCode.OK, """{"ok":true,"id":7,"items":[],"cuentas":[],"pagos":[],"presupuestos":{}}""");
        });

        using var svc = new CloudSyncService(_repo, _configPath, handler);
        await svc.LoginAsync("https://finanzas.mrmendz.com.pe", "test@demo.pe", "clave123");

        var g = new Gasto { Fecha = "2026-12-14", Categoria = "Bebidas", Descripcion = "Agua", Monto = 3m };
        var id = _repo.AgregarGasto(g);
        svc.EncolarAgregarGasto(id, g);

        mode = "offline";
        var rOff = await svc.SincronizarAsync();
        Assert.False(rOff.Success);
        Assert.True(rOff.IsOffline);
        Assert.Equal(1, svc.Pendientes);

        mode = "401";
        var rAuth = await svc.SincronizarAsync();
        Assert.False(rAuth.Success);
        Assert.True(rAuth.AuthExpired);
        Assert.Equal(1, svc.Pendientes);

        mode = "ok";
        var rOk = await svc.SincronizarAsync();
        Assert.True(rOk.Success);
        Assert.Equal(1, rOk.UploadedCount);
        Assert.Equal(0, svc.Pendientes);
    }

    private static HttpResponseMessage JsonResp(HttpStatusCode code, string json)
    {
        return new HttpResponseMessage(code)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private sealed class FakeApiHandler(Func<HttpRequestMessage, string?, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;
            return responder(request, body);
        }
    }
}
