using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FinanzasApp.Data;
using FinanzasApp.Models;

namespace FinanzasApp.Services;

public class SyncResult
{
    public bool Success { get; set; }
    public bool IsOffline { get; set; }
    public bool AuthExpired { get; set; }
    public int UploadedCount { get; set; }
    public int PendingCount { get; set; }
    public string Message { get; set; } = string.Empty;
}

public class CloudSyncService : IDisposable
{
    private readonly FinanceRepository _repo;
    private readonly string _configPath;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    public CloudSyncConfig Config { get; private set; }
    public bool IsSyncing { get; private set; }
    public bool EstaConectado => Config.IsConfigured;
    public int Pendientes => _repo.ContarColaSync();

    public event Action<SyncResult?>? SyncStatusChanged;

    public CloudSyncService(FinanceRepository repo, string? configPath = null, HttpMessageHandler? customHandler = null)
    {
        _repo = repo;
        _configPath = configPath ?? Path.Combine(
            Path.GetDirectoryName(repo.DbPath) ?? AppDomain.CurrentDomain.BaseDirectory,
            "sync_config.json");
        Config = CloudSyncConfig.Load(_configPath);

        if (customHandler != null)
        {
            _http = new HttpClient(customHandler, disposeHandler: false);
            _ownsHttpClient = true;
        }
        else
        {
            _http = new HttpClient();
            _ownsHttpClient = true;
        }

        _http.Timeout = TimeSpan.FromSeconds(15);
    }

    public static bool HayRedDisponible()
    {
        try
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
        catch
        {
            return true;
        }
    }

    public async Task<(bool Ok, string Message)> LoginAsync(
        string serverUrl,
        string email,
        string password,
        CancellationToken ct = default)
    {
        var baseUrl = CloudSyncConfig.NormalizeBaseUrl(serverUrl);
        if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
        {
            return (false, "Ingresa una URL válida de tu cPanel (ej. https://finanzas.mrmendz.com.pe).");
        }

        var emailClean = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(emailClean) || !emailClean.Contains('@'))
        {
            return (false, "Ingresa un correo electrónico válido.");
        }

        var passClean = password ?? string.Empty;
        if (passClean.Length < 6)
        {
            return (false, "Ingresa tu contraseña (mínimo 6 caracteres).");
        }

        var payload = JsonSerializer.Serialize(new
        {
            email = emailClean,
            password = passClean
        });

        return await AuthenticateAsync(baseUrl, "login", payload, ct);
    }

    public async Task<(bool Ok, string Message)> RegisterAsync(
        string serverUrl,
        string nombre,
        string email,
        string password,
        CancellationToken ct = default)
    {
        var baseUrl = CloudSyncConfig.NormalizeBaseUrl(serverUrl);
        if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
        {
            return (false, "Ingresa una URL válida de tu cPanel (ej. https://finanzas.mrmendz.com.pe).");
        }

        var nombreClean = (nombre ?? string.Empty).Trim();
        if (nombreClean.Length < 2)
        {
            return (false, "Escribe tu nombre completo (mínimo 2 caracteres).");
        }

        var emailClean = (email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(emailClean) || !emailClean.Contains('@'))
        {
            return (false, "Ingresa un correo electrónico válido.");
        }

        var passClean = password ?? string.Empty;
        if (passClean.Length < 6)
        {
            return (false, "La contraseña debe tener al menos 6 caracteres.");
        }

        var payload = JsonSerializer.Serialize(new
        {
            nombre = nombreClean,
            email = emailClean,
            password = passClean
        });

        return await AuthenticateAsync(baseUrl, "register", payload, ct);
    }

    private async Task<(bool Ok, string Message)> AuthenticateAsync(
        string baseUrl,
        string action,
        string payloadJson,
        CancellationToken ct)
    {
        var endpoint = $"{baseUrl}/api.php?action={action}";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
            };
            using var res = await _http.SendAsync(req, ct);
            var raw = await res.Content.ReadAsStringAsync(ct);

            using var doc = TryParseJson(raw);
            var ok = doc != null &&
                     doc.RootElement.TryGetProperty("ok", out var okProp) &&
                     okProp.ValueKind == JsonValueKind.True;

            if (!res.IsSuccessStatusCode || !ok)
            {
                var err = doc != null && doc.RootElement.TryGetProperty("error", out var errProp)
                    ? errProp.GetString()
                    : $"Error HTTP {(int)res.StatusCode}";
                return (false, string.IsNullOrWhiteSpace(err) ? "Credenciales incorrectas o error del servidor." : err);
            }

            var token = doc!.RootElement.TryGetProperty("token", out var tokProp)
                ? tokProp.GetString() ?? string.Empty
                : string.Empty;

            if (string.IsNullOrWhiteSpace(token))
            {
                return (false, "El servidor no devolvió un token válido.");
            }

            var prevUserId = Config.UserId;
            var newUserId = 0;
            var newNombre = "Usuario";
            var newEmail = string.Empty;
            var newRol = "user";

            if (doc.RootElement.TryGetProperty("user", out var uProp) && uProp.ValueKind == JsonValueKind.Object)
            {
                newUserId = GetInt(uProp, "id");
                newNombre = GetString(uProp, "nombre", "Usuario");
                newEmail = GetString(uProp, "email");
                newRol = GetString(uProp, "rol", "user");
            }

            if (prevUserId > 0 && newUserId > 0 && prevUserId != newUserId)
            {
                _repo.LimpiarColaSync();
            }

            Config.ServerUrl = baseUrl;
            Config.UserId = newUserId;
            Config.Usuario = newNombre;
            Config.Email = newEmail;
            Config.Rol = newRol;
            Config.Token = token;
            Config.AutoSyncEnabled = true;
            Config.Save(_configPath);

            NotificarCambio(null);
            return (true, action == "register"
                ? $"Cuenta creada y conectada ({newNombre})."
                : $"Sesión iniciada ({newNombre}).");
        }
        catch (HttpRequestException)
        {
            return (false, "No se pudo conectar al servidor. Verifica la URL y tu conexión a internet.");
        }
        catch (TaskCanceledException)
        {
            return (false, "Tiempo de espera agotado al conectar con tu cPanel.");
        }
        catch (Exception ex)
        {
            return (false, $"Error al conectar: {ex.Message}");
        }
    }

    public void Desconectar(bool limpiarCola = false)
    {
        Config.Token = string.Empty;
        Config.UserId = 0;
        Config.LastSyncUtc = null;
        Config.Save(_configPath);
        if (limpiarCola)
        {
            _repo.LimpiarColaSync();
        }
        NotificarCambio(null);
    }

    public void GuardarGitHubRepo(string rawRepo)
    {
        Config.GitHubRepo = AppUpdateService.NormalizeGitHubRepo(rawRepo);
        Config.Save(_configPath);
    }

    // ------------------------------------------------------------------
    // ENCOLAR CAMBIOS LOCALES PARA SUBIR A CPANEL (OFFLINE-FIRST)
    // ------------------------------------------------------------------
    public void EncolarAgregarIngreso(int localId, Ingreso ingreso)
    {
        if (!EstaConectado) return;
        var json = JsonSerializer.Serialize(new
        {
            fecha = ingreso.Fecha,
            concepto = ingreso.Concepto,
            categoria = ingreso.Categoria,
            monto = ingreso.Monto,
            notas = ingreso.Notas
        });
        _repo.EnqueueSyncOperation("ingresos", "POST", null, json, "ingreso", localId);
        NotificarCambio(null);
    }

    public void EncolarActualizarIngreso(Ingreso ingreso)
    {
        if (!EstaConectado) return;
        var json = JsonSerializer.Serialize(new
        {
            id = ingreso.Id,
            fecha = ingreso.Fecha,
            concepto = ingreso.Concepto,
            categoria = ingreso.Categoria,
            monto = ingreso.Monto,
            notas = ingreso.Notas
        });
        _repo.EnqueueSyncOperation("ingresos", "PUT", null, json, "ingreso", ingreso.Id);
        NotificarCambio(null);
    }

    public void EncolarEliminarIngreso(int id)
    {
        if (!EstaConectado) return;
        _repo.EnqueueSyncOperation("ingresos", "DELETE", $"id={id}", null, "ingreso", id);
        NotificarCambio(null);
    }

    public void EncolarAgregarGasto(int localId, Gasto gasto)
    {
        if (!EstaConectado) return;
        var json = JsonSerializer.Serialize(new
        {
            fecha = gasto.Fecha,
            categoria = gasto.Categoria,
            descripcion = gasto.Descripcion,
            monto = gasto.Monto,
            es_fuga = gasto.EsFuga
        });
        _repo.EnqueueSyncOperation("gastos", "POST", null, json, "gasto", localId);
        NotificarCambio(null);
    }

    public void EncolarActualizarGasto(Gasto gasto)
    {
        if (!EstaConectado) return;
        var json = JsonSerializer.Serialize(new
        {
            id = gasto.Id,
            fecha = gasto.Fecha,
            categoria = gasto.Categoria,
            descripcion = gasto.Descripcion,
            monto = gasto.Monto,
            es_fuga = gasto.EsFuga
        });
        _repo.EnqueueSyncOperation("gastos", "PUT", null, json, "gasto", gasto.Id);
        NotificarCambio(null);
    }

    public void EncolarEliminarGasto(int id)
    {
        if (!EstaConectado) return;
        _repo.EnqueueSyncOperation("gastos", "DELETE", $"id={id}", null, "gasto", id);
        NotificarCambio(null);
    }

    public void EncolarAgregarCuenta(int localId, CuentaPendiente cuenta, decimal interesInicial)
    {
        if (!EstaConectado) return;
        var json = JsonSerializer.Serialize(new
        {
            tipo_acreedor = cuenta.TipoAcreedor,
            acreedor = cuenta.Acreedor,
            descripcion = cuenta.Descripcion,
            monto_original = cuenta.MontoOriginal,
            tasa_interes = cuenta.TasaInteres,
            fecha_inicio = cuenta.FechaInicio,
            fecha_vencimiento = cuenta.FechaVencimiento,
            plazo_cuotas = cuenta.PlazoCuotas,
            interes_inicial = interesInicial
        });
        _repo.EnqueueSyncOperation("cuentas", "POST", null, json, "cuenta", localId);
        NotificarCambio(null);
    }

    public void EncolarActualizarCuenta(CuentaPendiente cuenta)
    {
        if (!EstaConectado) return;
        var json = JsonSerializer.Serialize(new
        {
            id = cuenta.Id,
            tipo_acreedor = cuenta.TipoAcreedor,
            acreedor = cuenta.Acreedor,
            descripcion = cuenta.Descripcion,
            monto_original = cuenta.MontoOriginal,
            tasa_interes = cuenta.TasaInteres,
            fecha_inicio = cuenta.FechaInicio,
            fecha_vencimiento = cuenta.FechaVencimiento,
            plazo_cuotas = cuenta.PlazoCuotas
        });
        _repo.EnqueueSyncOperation("cuentas", "PUT", null, json, "cuenta", cuenta.Id);
        NotificarCambio(null);
    }

    public void EncolarPagoCuenta(
        int cuentaId,
        string fecha,
        decimal montoCapital,
        decimal montoInteres,
        bool sumarCuota,
        string notas,
        string? nuevaFechaVencimiento)
    {
        if (!EstaConectado) return;
        var json = JsonSerializer.Serialize(new
        {
            cuenta_id = cuentaId,
            fecha,
            monto_capital = montoCapital,
            monto_interes = montoInteres,
            sumar_cuota = sumarCuota,
            notas = notas ?? string.Empty,
            nueva_fecha_vencimiento = nuevaFechaVencimiento ?? string.Empty
        });
        _repo.EnqueueSyncOperation("pago_cuenta", "POST", null, json, "pago", cuentaId);
        NotificarCambio(null);
    }

    public void EncolarEliminarCuenta(int id)
    {
        if (!EstaConectado) return;
        _repo.EnqueueSyncOperation("cuentas", "DELETE", $"id={id}", null, "cuenta", id);
        NotificarCambio(null);
    }

    public void EncolarPresupuestos(Dictionary<string, decimal> limites)
    {
        if (!EstaConectado) return;
        var json = JsonSerializer.Serialize(new { presupuestos = limites });
        _repo.EnqueueSyncOperation("presupuestos", "POST", null, json, "presupuesto", 0);
        NotificarCambio(null);
    }

    public void EncolarCargarEjemplo()
    {
        if (!EstaConectado) return;
        _repo.EnqueueSyncOperation("cargar_ejemplo", "POST", null, "{}", "demo", 0);
        NotificarCambio(null);
    }

    // ------------------------------------------------------------------
    // SINCRONIZACIÓN COMPLETA: SUBIR COLA FIFO + DESCARGAR MYSQL OFICIAL
    // ------------------------------------------------------------------
    public async Task<SyncResult> SincronizarAsync(CancellationToken ct = default)
    {
        if (!EstaConectado)
        {
            return new SyncResult
            {
                Success = false,
                PendingCount = _repo.ContarColaSync(),
                Message = "Modo solo local (no conectado a cPanel)."
            };
        }

        if (!await _syncLock.WaitAsync(0, ct))
        {
            return new SyncResult
            {
                Success = false,
                PendingCount = _repo.ContarColaSync(),
                Message = "Sincronización en curso..."
            };
        }

        IsSyncing = true;
        NotificarCambio(null);

        var uploaded = 0;
        try
        {
            // 1) Subir en orden FIFO cada cambio pendiente guardado offline
            var cola = _repo.ListarColaSync();
            var idMap = new Dictionary<(string Entity, int LocalId), int>();

            foreach (var op in cola)
            {
                var query = RemapQueryParams(op, idMap);
                var payload = RemapPayloadJson(op, idMap);

                var (doc, statusCode) = await SendApiAsync(op.Action, op.Method, query, payload, ct);

                if (statusCode == HttpStatusCode.Unauthorized)
                {
                    return FinalizarAuthExpirada(uploaded);
                }

                using (doc)
                {
                    if (op.Method == "POST" &&
                        op.LocalId > 0 &&
                        op.EntityType is "ingreso" or "gasto" or "cuenta" &&
                        doc.RootElement.TryGetProperty("id", out var idProp) &&
                        idProp.TryGetInt32(out var serverId) &&
                        serverId > 0)
                    {
                        idMap[(op.EntityType, op.LocalId)] = serverId;
                    }
                }

                // Quitar de la cola solo cuando cPanel MySQL confirmó el cambio
                _repo.EliminarOperacionSync(op.Id);
                uploaded++;
            }

            // 2) Descargar estado oficial desde MySQL para quedar 100% igual que el celular
            var ingresos = await FetchIngresosAsync(ct);
            var gastos = await FetchGastosAsync(ct);
            var (cuentas, pagos) = await FetchCuentasYPagosAsync(ct);
            var presupuestos = await FetchPresupuestosAsync(ct);

            _repo.ReemplazarTodoDesdeNube(ingresos, gastos, cuentas, pagos, presupuestos);

            Config.LastSyncUtc = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            Config.Save(_configPath);

            var okResult = new SyncResult
            {
                Success = true,
                UploadedCount = uploaded,
                PendingCount = _repo.ContarColaSync(),
                Message = uploaded > 0
                    ? $"Sincronizado ({uploaded} cambio{(uploaded == 1 ? "" : "s")} subido{(uploaded == 1 ? "" : "s")})."
                    : "Sincronizado con cPanel."
            };

            IsSyncing = false;
            NotificarCambio(okResult);
            return okResult;
        }
        catch (ApiUnauthorizedException)
        {
            return FinalizarAuthExpirada(uploaded);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            var offlineRes = new SyncResult
            {
                Success = false,
                IsOffline = true,
                UploadedCount = uploaded,
                PendingCount = _repo.ContarColaSync(),
                Message = "Sin conexión a internet. Tus datos quedan guardados localmente."
            };
            IsSyncing = false;
            NotificarCambio(offlineRes);
            return offlineRes;
        }
        catch (Exception ex)
        {
            var errRes = new SyncResult
            {
                Success = false,
                UploadedCount = uploaded,
                PendingCount = _repo.ContarColaSync(),
                Message = $"Error al sincronizar: {ex.Message}"
            };
            IsSyncing = false;
            NotificarCambio(errRes);
            return errRes;
        }
        finally
        {
            IsSyncing = false;
            _syncLock.Release();
        }
    }

    private SyncResult FinalizarAuthExpirada(int uploaded)
    {
        var authRes = new SyncResult
        {
            Success = false,
            AuthExpired = true,
            UploadedCount = uploaded,
            PendingCount = _repo.ContarColaSync(),
            Message = "Sesión vencida. Vuelve a ingresar tu PIN en 'Nube / cPanel' para subir tus pendientes."
        };
        IsSyncing = false;
        NotificarCambio(authRes);
        return authRes;
    }

    private static string RemapQueryParams(SyncOperation op, Dictionary<(string Entity, int LocalId), int> idMap)
    {
        if (op.Method != "DELETE" || string.IsNullOrWhiteSpace(op.EntityType))
            return op.QueryParams;

        if (op.LocalId > 0 && idMap.TryGetValue((op.EntityType, op.LocalId), out var mapped))
        {
            return $"id={mapped}";
        }

        return op.QueryParams;
    }

    private static string? RemapPayloadJson(SyncOperation op, Dictionary<(string Entity, int LocalId), int> idMap)
    {
        if (string.IsNullOrWhiteSpace(op.PayloadJson)) return null;

        try
        {
            var node = JsonNode.Parse(op.PayloadJson) as JsonObject;
            if (node == null) return op.PayloadJson;

            var changed = false;

            if (op.Method == "PUT" &&
                op.EntityType is "ingreso" or "gasto" or "cuenta" &&
                node["id"] is JsonValue idVal &&
                idVal.TryGetValue<int>(out var oldId) &&
                idMap.TryGetValue((op.EntityType, oldId), out var mappedId))
            {
                node["id"] = mappedId;
                changed = true;
            }

            if (op.Action == "pago_cuenta" &&
                node["cuenta_id"] is JsonValue cidVal &&
                cidVal.TryGetValue<int>(out var oldCid) &&
                idMap.TryGetValue(("cuenta", oldCid), out var mappedCid))
            {
                node["cuenta_id"] = mappedCid;
                changed = true;
            }

            return changed ? node.ToJsonString() : op.PayloadJson;
        }
        catch
        {
            return op.PayloadJson;
        }
    }

    private async Task<(JsonDocument Doc, HttpStatusCode StatusCode)> SendApiAsync(
        string action,
        string method,
        string? extraQuery,
        string? jsonBody,
        CancellationToken ct)
    {
        var apiBase = CloudSyncConfig.BuildApiEndpoint(Config.ServerUrl);
        var url = $"{apiBase}?action={Uri.EscapeDataString(action)}";
        if (!string.IsNullOrWhiteSpace(extraQuery))
        {
            url += "&" + extraQuery.TrimStart('&');
        }

        using var req = new HttpRequestMessage(new HttpMethod(method), url);
        if (!string.IsNullOrWhiteSpace(Config.Token))
        {
            req.Headers.Add("X-Auth-Token", Config.Token);
        }

        if (jsonBody != null && method is "POST" or "PUT")
        {
            req.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        using var res = await _http.SendAsync(req, ct);
        var raw = await res.Content.ReadAsStringAsync(ct);

        if (res.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new ApiUnauthorizedException();
        }

        var doc = TryParseJson(raw) ?? throw new InvalidOperationException("Respuesta no válida del servidor.");

        var isOk = doc.RootElement.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.True;
        if (!res.IsSuccessStatusCode || !isOk)
        {
            var err = doc.RootElement.TryGetProperty("error", out var errProp)
                ? errProp.GetString()
                : $"Error HTTP {(int)res.StatusCode}";
            doc.Dispose();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "Error en la API de cPanel." : err);
        }

        return (doc, res.StatusCode);
    }

    private async Task<List<Ingreso>> FetchIngresosAsync(CancellationToken ct)
    {
        var (doc, _) = await SendApiAsync("ingresos", "GET", "periodo=Todo", null, ct);
        using (doc)
        {
            var list = new List<Ingreso>();
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var el in items.EnumerateArray())
            {
                list.Add(new Ingreso
                {
                    Id = GetInt(el, "id"),
                    Fecha = GetString(el, "fecha", DateTime.Today.ToString("yyyy-MM-dd")),
                    Concepto = GetString(el, "concepto"),
                    Categoria = GetString(el, "categoria", "Sueldo"),
                    Monto = GetDecimal(el, "monto"),
                    Notas = GetString(el, "notas")
                });
            }
            return list;
        }
    }

    private async Task<List<Gasto>> FetchGastosAsync(CancellationToken ct)
    {
        var (doc, _) = await SendApiAsync("gastos", "GET", "periodo=Todo&categoria=Todas", null, ct);
        using (doc)
        {
            var list = new List<Gasto>();
            if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                return list;

            foreach (var el in items.EnumerateArray())
            {
                list.Add(new Gasto
                {
                    Id = GetInt(el, "id"),
                    Fecha = GetString(el, "fecha", DateTime.Today.ToString("yyyy-MM-dd")),
                    Categoria = GetString(el, "categoria", "Otros"),
                    Descripcion = GetString(el, "descripcion"),
                    Monto = GetDecimal(el, "monto"),
                    EsFuga = GetBool(el, "es_fuga", true)
                });
            }
            return list;
        }
    }

    private async Task<(List<CuentaPendiente> Cuentas, List<PagoCuenta> Pagos)> FetchCuentasYPagosAsync(CancellationToken ct)
    {
        var (doc, _) = await SendApiAsync("cuentas", "GET", null, null, ct);
        using (doc)
        {
            var cuentas = new List<CuentaPendiente>();
            if (doc.RootElement.TryGetProperty("cuentas", out var arrCue) && arrCue.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arrCue.EnumerateArray())
                {
                    cuentas.Add(new CuentaPendiente
                    {
                        Id = GetInt(el, "id"),
                        TipoAcreedor = GetString(el, "tipo_acreedor", "Entidad"),
                        Acreedor = GetString(el, "acreedor"),
                        Descripcion = GetString(el, "descripcion"),
                        MontoOriginal = GetDecimal(el, "monto_original"),
                        TasaInteres = GetDecimal(el, "tasa_interes"),
                        FechaInicio = GetString(el, "fecha_inicio", DateTime.Today.ToString("yyyy-MM-dd")),
                        FechaVencimiento = GetString(el, "fecha_vencimiento", DateTime.Today.ToString("yyyy-MM-dd")),
                        PlazoCuotas = Math.Max(1, GetInt(el, "plazo_cuotas", 1)),
                        CuotasPagadas = Math.Max(0, GetInt(el, "cuotas_pagadas")),
                        CapitalPagado = GetDecimal(el, "capital_pagado"),
                        InteresPagado = GetDecimal(el, "interes_pagado"),
                        Estado = GetString(el, "estado", "Pendiente")
                    });
                }
            }

            var pagos = new List<PagoCuenta>();
            if (doc.RootElement.TryGetProperty("pagos", out var arrPag) && arrPag.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arrPag.EnumerateArray())
                {
                    pagos.Add(new PagoCuenta
                    {
                        Id = GetInt(el, "id"),
                        CuentaId = GetInt(el, "cuenta_id"),
                        Acreedor = GetString(el, "acreedor"),
                        Fecha = GetString(el, "fecha", DateTime.Today.ToString("yyyy-MM-dd")),
                        MontoCapital = GetDecimal(el, "monto_capital"),
                        MontoInteres = GetDecimal(el, "monto_interes"),
                        Notas = GetString(el, "notas")
                    });
                }
            }

            return (cuentas, pagos);
        }
    }

    private async Task<Dictionary<string, decimal>> FetchPresupuestosAsync(CancellationToken ct)
    {
        var (doc, _) = await SendApiAsync("presupuestos", "GET", null, null, ct);
        using (doc)
        {
            var map = new Dictionary<string, decimal>();
            if (doc.RootElement.TryGetProperty("presupuestos", out var obj) && obj.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in obj.EnumerateObject())
                {
                    map[prop.Name] = ParseElementDecimal(prop.Value);
                }
            }
            return map;
        }
    }

    private void NotificarCambio(SyncResult? result)
    {
        SyncStatusChanged?.Invoke(result);
    }

    private static JsonDocument? TryParseJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            return JsonDocument.Parse(raw);
        }
        catch
        {
            return null;
        }
    }

    private static string GetString(JsonElement el, string prop, string fallback = "")
    {
        if (!el.TryGetProperty(prop, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
        return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? fallback) : v.ToString();
    }

    private static int GetInt(JsonElement el, string prop, int fallback = 0)
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return fallback;
    }

    private static decimal GetDecimal(JsonElement el, string prop, decimal fallback = 0m)
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        return ParseElementDecimal(v, fallback);
    }

    private static decimal ParseElementDecimal(JsonElement v, decimal fallback = 0m)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return Math.Round(d, 2);
        if (v.ValueKind == JsonValueKind.String &&
            decimal.TryParse(v.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var s))
            return Math.Round(s, 2);
        return fallback;
    }

    private static bool GetBool(JsonElement el, string prop, bool fallback = true)
    {
        if (!el.TryGetProperty(prop, out var v)) return fallback;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => v.TryGetInt32(out var i) && i != 0,
            JsonValueKind.String => v.GetString() is "1" or "true" or "True",
            _ => fallback
        };
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
            _http.Dispose();
        _syncLock.Dispose();
    }

    private sealed class ApiUnauthorizedException : Exception { }
}
