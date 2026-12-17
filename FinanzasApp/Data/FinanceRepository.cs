using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using FinanzasApp.Models;
using Microsoft.Data.Sqlite;

namespace FinanzasApp.Data;

public class FinanceRepository
{
    public string DbPath { get; }
    private readonly string _connectionString;

    public FinanceRepository(string? dbPath = null)
    {
        DbPath = dbPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "finanzas.db");
        var dir = Path.GetDirectoryName(DbPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        InitializeDatabase();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeDatabase()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS ingresos (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                fecha TEXT NOT NULL,
                concepto TEXT NOT NULL,
                categoria TEXT NOT NULL,
                monto REAL NOT NULL CHECK(monto >= 0),
                notas TEXT DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS gastos (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                fecha TEXT NOT NULL,
                categoria TEXT NOT NULL,
                descripcion TEXT NOT NULL,
                monto REAL NOT NULL CHECK(monto >= 0),
                es_fuga INTEGER NOT NULL DEFAULT 1
            );

            CREATE TABLE IF NOT EXISTS cuentas_pendientes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                tipo_acreedor TEXT NOT NULL DEFAULT 'Entidad',
                acreedor TEXT NOT NULL,
                descripcion TEXT DEFAULT '',
                monto_original REAL NOT NULL CHECK(monto_original > 0),
                tasa_interes REAL NOT NULL DEFAULT 0.0 CHECK(tasa_interes >= 0),
                fecha_inicio TEXT NOT NULL,
                fecha_vencimiento TEXT NOT NULL,
                plazo_cuotas INTEGER NOT NULL DEFAULT 1 CHECK(plazo_cuotas >= 1),
                cuotas_pagadas INTEGER NOT NULL DEFAULT 0 CHECK(cuotas_pagadas >= 0),
                capital_pagado REAL NOT NULL DEFAULT 0.0 CHECK(capital_pagado >= 0),
                interes_pagado REAL NOT NULL DEFAULT 0.0 CHECK(interes_pagado >= 0),
                estado TEXT NOT NULL DEFAULT 'Pendiente'
            );

            CREATE TABLE IF NOT EXISTS pagos_cuentas (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                cuenta_id INTEGER NOT NULL,
                fecha TEXT NOT NULL,
                monto_capital REAL NOT NULL DEFAULT 0.0 CHECK(monto_capital >= 0),
                monto_interes REAL NOT NULL DEFAULT 0.0 CHECK(monto_interes >= 0),
                notas TEXT DEFAULT '',
                FOREIGN KEY (cuenta_id) REFERENCES cuentas_pendientes(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS presupuestos (
                clave TEXT PRIMARY KEY,
                monto REAL NOT NULL DEFAULT 0.0 CHECK(monto >= 0)
            );

            CREATE TABLE IF NOT EXISTS sync_queue (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                action TEXT NOT NULL,
                method TEXT NOT NULL,
                query_params TEXT DEFAULT '',
                payload_json TEXT DEFAULT '',
                entity_type TEXT DEFAULT '',
                local_id INTEGER NOT NULL DEFAULT 0,
                created_at TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();

        // Migración segura para bases existentes sin columna tipo_acreedor
        try
        {
            using var mig = conn.CreateCommand();
            mig.CommandText = "ALTER TABLE cuentas_pendientes ADD COLUMN tipo_acreedor TEXT NOT NULL DEFAULT 'Entidad';";
            mig.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // La columna ya existe
        }

        foreach (var clave in FinanceConstants.CategoriasGasto.Append("Meta de Ahorro"))
        {
            using var ins = conn.CreateCommand();
            ins.CommandText = "INSERT OR IGNORE INTO presupuestos (clave, monto) VALUES ($clave, 0.0);";
            ins.Parameters.AddWithValue("$clave", clave);
            ins.ExecuteNonQuery();
        }
    }

    // ------------------------------------------------------------------
    // INGRESOS (Dinero ganado)
    // ------------------------------------------------------------------
    public int AgregarIngreso(Ingreso ingreso)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ingresos (fecha, concepto, categoria, monto, notas)
            VALUES ($fecha, $concepto, $categoria, $monto, $notas);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$fecha", ingreso.Fecha.Trim());
        cmd.Parameters.AddWithValue("$concepto", ingreso.Concepto.Trim());
        cmd.Parameters.AddWithValue("$categoria", ingreso.Categoria.Trim());
        cmd.Parameters.AddWithValue("$monto", (double)Math.Round(ingreso.Monto, 2));
        cmd.Parameters.AddWithValue("$notas", ingreso.Notas.Trim());
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void ActualizarIngreso(Ingreso ingreso)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE ingresos
            SET fecha = $fecha, concepto = $concepto, categoria = $categoria, monto = $monto, notas = $notas
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", ingreso.Id);
        cmd.Parameters.AddWithValue("$fecha", ingreso.Fecha.Trim());
        cmd.Parameters.AddWithValue("$concepto", ingreso.Concepto.Trim());
        cmd.Parameters.AddWithValue("$categoria", ingreso.Categoria.Trim());
        cmd.Parameters.AddWithValue("$monto", (double)Math.Round(ingreso.Monto, 2));
        cmd.Parameters.AddWithValue("$notas", ingreso.Notas.Trim());
        cmd.ExecuteNonQuery();
    }

    public void EliminarIngreso(int id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ingresos WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public List<Ingreso> ListarIngresos(string periodo = "Todo")
    {
        var lista = new List<Ingreso>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        var (whereSql, paramVal) = BuildFechaFilter("fecha", periodo);
        cmd.CommandText = $"SELECT id, fecha, concepto, categoria, monto, notas FROM ingresos {whereSql} ORDER BY fecha DESC, id DESC;";
        if (paramVal != null) cmd.Parameters.AddWithValue("$fechaFiltro", paramVal);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            lista.Add(new Ingreso
            {
                Id = reader.GetInt32(0),
                Fecha = reader.GetString(1),
                Concepto = reader.GetString(2),
                Categoria = reader.GetString(3),
                Monto = Math.Round((decimal)reader.GetDouble(4), 2),
                Notas = reader.IsDBNull(5) ? "" : reader.GetString(5)
            });
        }
        return lista;
    }

    // ------------------------------------------------------------------
    // GASTOS / DINERO PERDIDO
    // ------------------------------------------------------------------
    public int AgregarGasto(Gasto gasto)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO gastos (fecha, categoria, descripcion, monto, es_fuga)
            VALUES ($fecha, $categoria, $descripcion, $monto, $esFuga);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$fecha", gasto.Fecha.Trim());
        cmd.Parameters.AddWithValue("$categoria", gasto.Categoria.Trim());
        cmd.Parameters.AddWithValue("$descripcion", gasto.Descripcion.Trim());
        cmd.Parameters.AddWithValue("$monto", (double)Math.Round(gasto.Monto, 2));
        cmd.Parameters.AddWithValue("$esFuga", gasto.EsFuga ? 1 : 0);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void ActualizarGasto(Gasto gasto)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE gastos
            SET fecha = $fecha, categoria = $categoria, descripcion = $descripcion, monto = $monto, es_fuga = $esFuga
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", gasto.Id);
        cmd.Parameters.AddWithValue("$fecha", gasto.Fecha.Trim());
        cmd.Parameters.AddWithValue("$categoria", gasto.Categoria.Trim());
        cmd.Parameters.AddWithValue("$descripcion", gasto.Descripcion.Trim());
        cmd.Parameters.AddWithValue("$monto", (double)Math.Round(gasto.Monto, 2));
        cmd.Parameters.AddWithValue("$esFuga", gasto.EsFuga ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public void EliminarGasto(int id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM gastos WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public List<Gasto> ListarGastos(string periodo = "Todo", string? categoria = null)
    {
        var lista = new List<Gasto>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        var clauses = new List<string>();
        var (cond, paramVal) = BuildFechaCondition("fecha", periodo);
        if (!string.IsNullOrEmpty(cond))
        {
            clauses.Add(cond);
            cmd.Parameters.AddWithValue("$fechaFiltro", paramVal!);
        }
        if (!string.IsNullOrWhiteSpace(categoria) && categoria != "Todas")
        {
            clauses.Add("categoria = $categoria");
            cmd.Parameters.AddWithValue("$categoria", categoria);
        }

        var whereSql = clauses.Count > 0 ? "WHERE " + string.Join(" AND ", clauses) : "";
        cmd.CommandText = $"SELECT id, fecha, categoria, descripcion, monto, es_fuga FROM gastos {whereSql} ORDER BY fecha DESC, id DESC;";

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            lista.Add(new Gasto
            {
                Id = reader.GetInt32(0),
                Fecha = reader.GetString(1),
                Categoria = reader.GetString(2),
                Descripcion = reader.GetString(3),
                Monto = Math.Round((decimal)reader.GetDouble(4), 2),
                EsFuga = reader.GetInt32(5) != 0
            });
        }
        return lista;
    }

    // ------------------------------------------------------------------
    // CUENTAS PENDIENTES, TIEMPO DE PAGO E INTERESES
    // ------------------------------------------------------------------
    public int AgregarCuenta(CuentaPendiente cuenta, decimal interesInicial = 0m)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO cuentas_pendientes (
                tipo_acreedor, acreedor, descripcion, monto_original, tasa_interes,
                fecha_inicio, fecha_vencimiento, plazo_cuotas,
                cuotas_pagadas, capital_pagado, interes_pagado, estado
            )
            VALUES (
                $tipo, $acreedor, $descripcion, $monto, $tasa,
                $inicio, $venc, $plazo,
                0, 0.0, $intIni, 'Pendiente'
            );
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$tipo", string.IsNullOrWhiteSpace(cuenta.TipoAcreedor) ? "Entidad" : cuenta.TipoAcreedor.Trim());
        cmd.Parameters.AddWithValue("$acreedor", cuenta.Acreedor.Trim());
        cmd.Parameters.AddWithValue("$descripcion", cuenta.Descripcion.Trim());
        cmd.Parameters.AddWithValue("$monto", (double)Math.Round(cuenta.MontoOriginal, 2));
        cmd.Parameters.AddWithValue("$tasa", (double)Math.Round(cuenta.TasaInteres, 2));
        cmd.Parameters.AddWithValue("$inicio", cuenta.FechaInicio.Trim());
        cmd.Parameters.AddWithValue("$venc", cuenta.FechaVencimiento.Trim());
        cmd.Parameters.AddWithValue("$plazo", Math.Max(1, cuenta.PlazoCuotas));
        cmd.Parameters.AddWithValue("$intIni", (double)Math.Max(0m, Math.Round(interesInicial, 2)));
        var id = Convert.ToInt32(cmd.ExecuteScalar());

        if (interesInicial > 0m)
        {
            using var pcmd = conn.CreateCommand();
            pcmd.Transaction = tx;
            pcmd.CommandText = """
                INSERT INTO pagos_cuentas (cuenta_id, fecha, monto_capital, monto_interes, notas)
                VALUES ($cid, $fecha, 0.0, $inte, 'Interés inicial registrado');
                """;
            pcmd.Parameters.AddWithValue("$cid", id);
            pcmd.Parameters.AddWithValue("$fecha", cuenta.FechaInicio.Trim());
            pcmd.Parameters.AddWithValue("$inte", (double)Math.Round(interesInicial, 2));
            pcmd.ExecuteNonQuery();
        }

        tx.Commit();
        return id;
    }

    public void ActualizarCuenta(CuentaPendiente cuenta)
    {
        using var conn = OpenConnection();
        using var sel = conn.CreateCommand();
        sel.CommandText = "SELECT capital_pagado, interes_pagado, cuotas_pagadas FROM cuentas_pendientes WHERE id = $id;";
        sel.Parameters.AddWithValue("$id", cuenta.Id);
        using var r = sel.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException("Cuenta no encontrada.");

        var cap = (decimal)r.GetDouble(0);
        var inte = (decimal)r.GetDouble(1);
        var cuotasPagadas = Math.Min(r.GetInt32(2), Math.Max(1, cuenta.PlazoCuotas));
        r.Close();

        var estado = cap >= cuenta.MontoOriginal - 0.009m
            ? "Pagado"
            : (cap > 0m || inte > 0m ? "Parcial" : "Pendiente");

        using var upd = conn.CreateCommand();
        upd.CommandText = """
            UPDATE cuentas_pendientes
            SET tipo_acreedor = $tipo, acreedor = $acreedor, descripcion = $desc, monto_original = $monto, tasa_interes = $tasa,
                fecha_inicio = $inicio, fecha_vencimiento = $venc, plazo_cuotas = $plazo,
                cuotas_pagadas = $cuotas, estado = $estado
            WHERE id = $id;
            """;
        upd.Parameters.AddWithValue("$id", cuenta.Id);
        upd.Parameters.AddWithValue("$tipo", string.IsNullOrWhiteSpace(cuenta.TipoAcreedor) ? "Entidad" : cuenta.TipoAcreedor.Trim());
        upd.Parameters.AddWithValue("$acreedor", cuenta.Acreedor.Trim());
        upd.Parameters.AddWithValue("$desc", cuenta.Descripcion.Trim());
        upd.Parameters.AddWithValue("$monto", (double)Math.Round(cuenta.MontoOriginal, 2));
        upd.Parameters.AddWithValue("$tasa", (double)Math.Round(cuenta.TasaInteres, 2));
        upd.Parameters.AddWithValue("$inicio", cuenta.FechaInicio.Trim());
        upd.Parameters.AddWithValue("$venc", cuenta.FechaVencimiento.Trim());
        upd.Parameters.AddWithValue("$plazo", Math.Max(1, cuenta.PlazoCuotas));
        upd.Parameters.AddWithValue("$cuotas", cuotasPagadas);
        upd.Parameters.AddWithValue("$estado", estado);
        upd.ExecuteNonQuery();
    }

    public void RegistrarPagoCuenta(
        int cuentaId,
        string fecha,
        decimal montoCapital,
        decimal montoInteres,
        bool sumarCuota = true,
        string notas = "",
        string? nuevaFechaVencimiento = null)
    {
        montoCapital = Math.Max(0m, Math.Round(montoCapital, 2));
        montoInteres = Math.Max(0m, Math.Round(montoInteres, 2));
        if (montoCapital == 0m && montoInteres == 0m)
            throw new ArgumentException("Ingresa un monto de capital o de interés mayor a 0.");

        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        using var sel = conn.CreateCommand();
        sel.Transaction = tx;
        sel.CommandText = """
            SELECT monto_original, capital_pagado, interes_pagado, plazo_cuotas, cuotas_pagadas, fecha_vencimiento
            FROM cuentas_pendientes WHERE id = $id;
            """;
        sel.Parameters.AddWithValue("$id", cuentaId);
        using var r = sel.ExecuteReader();
        if (!r.Read()) throw new InvalidOperationException("Cuenta pendiente no encontrada.");

        var montoOriginal = (decimal)r.GetDouble(0);
        var capActual = (decimal)r.GetDouble(1);
        var intActual = (decimal)r.GetDouble(2);
        var plazo = r.GetInt32(3);
        var cuotasActuales = r.GetInt32(4);
        var vencActual = r.GetString(5);
        r.Close();

        using var ins = conn.CreateCommand();
        ins.Transaction = tx;
        ins.CommandText = """
            INSERT INTO pagos_cuentas (cuenta_id, fecha, monto_capital, monto_interes, notas)
            VALUES ($cid, $fecha, $cap, $inte, $notas);
            """;
        ins.Parameters.AddWithValue("$cid", cuentaId);
        ins.Parameters.AddWithValue("$fecha", fecha.Trim());
        ins.Parameters.AddWithValue("$cap", (double)montoCapital);
        ins.Parameters.AddWithValue("$inte", (double)montoInteres);
        ins.Parameters.AddWithValue("$notas", notas.Trim());
        ins.ExecuteNonQuery();

        var nuevoCap = Math.Round(capActual + montoCapital, 2);
        var nuevoInt = Math.Round(intActual + montoInteres, 2);
        var nuevasCuotas = Math.Min(plazo, cuotasActuales + (sumarCuota ? 1 : 0));

        string estado;
        if (nuevoCap >= montoOriginal - 0.009m)
        {
            estado = "Pagado";
            nuevasCuotas = plazo;
        }
        else if (nuevoCap > 0m || nuevoInt > 0m)
        {
            estado = "Parcial";
        }
        else
        {
            estado = "Pendiente";
        }

        var vencFinal = !string.IsNullOrWhiteSpace(nuevaFechaVencimiento)
            ? nuevaFechaVencimiento.Trim()
            : vencActual;

        using var upd = conn.CreateCommand();
        upd.Transaction = tx;
        upd.CommandText = """
            UPDATE cuentas_pendientes
            SET capital_pagado = $cap,
                interes_pagado = $inte,
                cuotas_pagadas = $cuotas,
                estado = $estado,
                fecha_vencimiento = $venc
            WHERE id = $id;
            """;
        upd.Parameters.AddWithValue("$cap", (double)nuevoCap);
        upd.Parameters.AddWithValue("$inte", (double)nuevoInt);
        upd.Parameters.AddWithValue("$cuotas", nuevasCuotas);
        upd.Parameters.AddWithValue("$estado", estado);
        upd.Parameters.AddWithValue("$venc", vencFinal);
        upd.Parameters.AddWithValue("$id", cuentaId);
        upd.ExecuteNonQuery();

        tx.Commit();
    }

    public void EliminarCuenta(int id)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM cuentas_pendientes WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public List<CuentaPendiente> ListarCuentas(bool soloPendientes = false)
    {
        var lista = new List<CuentaPendiente>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        var whereSql = soloPendientes ? "WHERE estado != 'Pagado'" : "";
        cmd.CommandText = $"""
            SELECT id, tipo_acreedor, acreedor, descripcion, monto_original, tasa_interes,
                   fecha_inicio, fecha_vencimiento, plazo_cuotas, cuotas_pagadas,
                   capital_pagado, interes_pagado, estado
            FROM cuentas_pendientes
            {whereSql}
            ORDER BY CASE WHEN estado = 'Pagado' THEN 1 ELSE 0 END ASC, fecha_vencimiento ASC, id DESC;
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            lista.Add(new CuentaPendiente
            {
                Id = reader.GetInt32(0),
                TipoAcreedor = reader.IsDBNull(1) ? "Entidad" : reader.GetString(1),
                Acreedor = reader.GetString(2),
                Descripcion = reader.IsDBNull(3) ? "" : reader.GetString(3),
                MontoOriginal = Math.Round((decimal)reader.GetDouble(4), 2),
                TasaInteres = Math.Round((decimal)reader.GetDouble(5), 2),
                FechaInicio = reader.GetString(6),
                FechaVencimiento = reader.GetString(7),
                PlazoCuotas = reader.GetInt32(8),
                CuotasPagadas = reader.GetInt32(9),
                CapitalPagado = Math.Round((decimal)reader.GetDouble(10), 2),
                InteresPagado = Math.Round((decimal)reader.GetDouble(11), 2),
                Estado = reader.GetString(12)
            });
        }
        return lista;
    }

    public List<PagoCuenta> ListarPagos(int? cuentaId = null)
    {
        var lista = new List<PagoCuenta>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();

        if (cuentaId.HasValue)
        {
            cmd.CommandText = """
                SELECT p.id, p.cuenta_id, c.acreedor, p.fecha, p.monto_capital, p.monto_interes, p.notas
                FROM pagos_cuentas p
                JOIN cuentas_pendientes c ON c.id = p.cuenta_id
                WHERE p.cuenta_id = $cid
                ORDER BY p.fecha DESC, p.id DESC;
                """;
            cmd.Parameters.AddWithValue("$cid", cuentaId.Value);
        }
        else
        {
            cmd.CommandText = """
                SELECT p.id, p.cuenta_id, c.acreedor, p.fecha, p.monto_capital, p.monto_interes, p.notas
                FROM pagos_cuentas p
                JOIN cuentas_pendientes c ON c.id = p.cuenta_id
                ORDER BY p.fecha DESC, p.id DESC;
                """;
        }

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            lista.Add(new PagoCuenta
            {
                Id = reader.GetInt32(0),
                CuentaId = reader.GetInt32(1),
                Acreedor = reader.GetString(2),
                Fecha = reader.GetString(3),
                MontoCapital = Math.Round((decimal)reader.GetDouble(4), 2),
                MontoInteres = Math.Round((decimal)reader.GetDouble(5), 2),
                Notas = reader.IsDBNull(6) ? "" : reader.GetString(6)
            });
        }
        return lista;
    }

    // ------------------------------------------------------------------
    // PRESUPUESTOS Y METAS
    // ------------------------------------------------------------------
    public Dictionary<string, decimal> ObtenerPresupuestos()
    {
        var map = new Dictionary<string, decimal>();
        foreach (var k in FinanceConstants.CategoriasGasto.Append("Meta de Ahorro"))
            map[k] = 0m;

        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT clave, monto FROM presupuestos;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            map[r.GetString(0)] = Math.Round((decimal)r.GetDouble(1), 2);
        }
        return map;
    }

    public void GuardarPresupuestos(Dictionary<string, decimal> limites)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();
        foreach (var kv in limites)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO presupuestos (clave, monto) VALUES ($clave, $monto)
                ON CONFLICT(clave) DO UPDATE SET monto = excluded.monto;
                """;
            cmd.Parameters.AddWithValue("$clave", kv.Key);
            cmd.Parameters.AddWithValue("$monto", (double)Math.Max(0m, Math.Round(kv.Value, 2)));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // ------------------------------------------------------------------
    // ANALÍTICA Y RESUMEN FINANCIERO
    // ------------------------------------------------------------------
    public ResumenFinanciero ObtenerResumen(string periodo = "Todo")
    {
        var (whereSql, paramVal) = BuildFechaFilter("fecha", periodo);
        decimal totalIngresos, totalGastos, totalFuga, capPagadoPeriodo, intPagadoPeriodo;
        var gastosPorCat = FinanceConstants.CategoriasGasto.ToDictionary(c => c, _ => 0m);
        var conteoPorCat = FinanceConstants.CategoriasGasto.ToDictionary(c => c, _ => 0);

        using (var conn = OpenConnection())
        {
            totalIngresos = ScalarDecimal(conn, $"SELECT COALESCE(SUM(monto), 0) FROM ingresos {whereSql};", paramVal);
            totalGastos = ScalarDecimal(conn, $"SELECT COALESCE(SUM(monto), 0) FROM gastos {whereSql};", paramVal);

            var whereFuga = string.IsNullOrEmpty(whereSql)
                ? "WHERE es_fuga = 1"
                : $"{whereSql} AND es_fuga = 1";
            totalFuga = ScalarDecimal(conn, $"SELECT COALESCE(SUM(monto), 0) FROM gastos {whereFuga};", paramVal);

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT categoria, COALESCE(SUM(monto), 0), COUNT(*) FROM gastos {whereSql} GROUP BY categoria;";
                if (paramVal != null) cmd.Parameters.AddWithValue("$fechaFiltro", paramVal);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var cat = r.GetString(0);
                    gastosPorCat[cat] = Math.Round((decimal)r.GetDouble(1), 2);
                    conteoPorCat[cat] = r.GetInt32(2);
                }
            }

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = $"SELECT COALESCE(SUM(monto_capital), 0), COALESCE(SUM(monto_interes), 0) FROM pagos_cuentas {whereSql};";
                if (paramVal != null) cmd.Parameters.AddWithValue("$fechaFiltro", paramVal);
                using var r = cmd.ExecuteReader();
                r.Read();
                capPagadoPeriodo = Math.Round((decimal)r.GetDouble(0), 2);
                intPagadoPeriodo = Math.Round((decimal)r.GetDouble(1), 2);
            }
        }

        var cuentas = ListarCuentas();
        var cuentasActivas = cuentas.Where(c => c.Estado != "Pagado").ToList();
        var totalPendiente = Math.Round(cuentasActivas.Sum(c => c.SaldoPendiente), 2);
        var totalOriginal = Math.Round(cuentas.Sum(c => c.MontoOriginal), 2);
        var totalCapHistorico = Math.Round(cuentas.Sum(c => c.CapitalPagado), 2);
        var totalIntHistorico = Math.Round(cuentas.Sum(c => c.InteresPagado), 2);

        var interesMostrado = periodo == "Todo" ? totalIntHistorico : intPagadoPeriodo;
        var balanceNeto = Math.Round(totalIngresos - totalGastos - capPagadoPeriodo - interesMostrado, 2);
        var pctGastado = totalIngresos > 0 ? Math.Round((double)(totalGastos / totalIngresos) * 100.0, 1) : 0.0;

        var presupuestos = ObtenerPresupuestos();
        var metaAhorro = presupuestos.GetValueOrDefault("Meta de Ahorro", 0m);
        var metaPct = metaAhorro > 0
            ? Math.Clamp(Math.Round((double)(balanceNeto / metaAhorro) * 100.0, 1), 0.0, 100.0)
            : 0.0;

        var maxCatVal = Math.Max(1m, gastosPorCat.Values.DefaultIfEmpty(0m).Max());
        var categoriasResumen = FinanceConstants.CategoriasGasto
            .Select(cat =>
            {
                var val = gastosPorCat.GetValueOrDefault(cat, 0m);
                var lim = presupuestos.GetValueOrDefault(cat, 0m);
                var pct = totalGastos > 0 ? Math.Round((double)(val / totalGastos) * 100.0, 1) : 0.0;
                var denomBar = lim > 0 ? Math.Max(lim, val) : maxCatVal;
                var barPct = denomBar > 0 ? Math.Min(100.0, Math.Round((double)(val / denomBar) * 100.0, 1)) : 0.0;
                return new CategoriaFugaResumen
                {
                    Categoria = cat,
                    Total = val,
                    Cantidad = conteoPorCat.GetValueOrDefault(cat, 0),
                    Porcentaje = pct,
                    PorcentajeBarra = barPct,
                    Limite = lim,
                    ColorHex = FinanceConstants.ColoresCategoria.GetValueOrDefault(cat, "#94A3B8")
                };
            })
            .OrderByDescending(c => c.Total)
            .ToList();

        for (int i = 0; i < categoriasResumen.Count; i++)
            categoriasResumen[i].Ranking = i + 1;

        var mayor = categoriasResumen.FirstOrDefault(c => c.Total > 0);
        var excedidas = categoriasResumen.Where(c => c.Excedido).Select(c => c.Categoria).ToList();

        return new ResumenFinanciero
        {
            Periodo = periodo,
            TotalIngresos = totalIngresos,
            TotalGastos = totalGastos,
            TotalFuga = totalFuga,
            TotalPendiente = totalPendiente,
            TotalCapitalOriginal = totalOriginal,
            TotalCapitalPagadoHistorico = totalCapHistorico,
            CapitalPagadoPeriodo = capPagadoPeriodo,
            InteresPagado = interesMostrado,
            InteresPagadoHistorico = totalIntHistorico,
            BalanceNeto = balanceNeto,
            PorcentajeGastado = pctGastado,
            MayorFugaCategoria = mayor?.Categoria ?? "Ninguna",
            MayorFugaMonto = mayor?.Total ?? 0m,
            MetaAhorro = metaAhorro,
            MetaAhorroPct = metaPct,
            CantidadCuentasActivas = cuentasActivas.Count,
            CuentasVencidas = cuentasActivas.Count(c => c.Urgencia == "vencido"),
            CuentasPronto = cuentasActivas.Count(c => c.Urgencia == "pronto"),
            Categorias = categoriasResumen,
            Cuentas = cuentas,
            CuentasActivas = cuentasActivas,
            Presupuestos = presupuestos,
            CategoriasExcedidas = excedidas
        };
    }

    // ------------------------------------------------------------------
    // EXPORTAR CSV Y DATOS DE EJEMPLO
    // ------------------------------------------------------------------
    public List<string> ExportarCsv(string carpetaDestino)
    {
        Directory.CreateDirectory(carpetaDestino);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var archivos = new List<string>();

        static string Esc(string? s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";

        // 1. Ingresos
        var pIng = Path.Combine(carpetaDestino, $"ingresos_{stamp}.csv");
        using (var sw = new StreamWriter(pIng, false, utf8Bom))
        {
            sw.WriteLine("ID,Fecha,Concepto,Categoría,Monto (S/),Notas");
            foreach (var r in ListarIngresos())
            {
                sw.WriteLine($"{r.Id},{r.Fecha},{Esc(r.Concepto)},{Esc(r.Categoria)},{r.Monto.ToString("F2", CultureInfo.InvariantCulture)},{Esc(r.Notas)}");
            }
        }
        archivos.Add(pIng);

        // 2. Gastos / Dinero perdido
        var pGas = Path.Combine(carpetaDestino, $"gastos_dinero_perdido_{stamp}.csv");
        using (var sw = new StreamWriter(pGas, false, utf8Bom))
        {
            sw.WriteLine("ID,Fecha,Categoría,Descripción,Monto (S/),Es Fuga");
            foreach (var r in ListarGastos())
            {
                sw.WriteLine($"{r.Id},{r.Fecha},{Esc(r.Categoria)},{Esc(r.Descripcion)},{r.Monto.ToString("F2", CultureInfo.InvariantCulture)},{(r.EsFuga ? "Sí" : "No")}");
            }
        }
        archivos.Add(pGas);

        // 3. Cuentas pendientes e intereses
        var pCue = Path.Combine(carpetaDestino, $"cuentas_pendientes_{stamp}.csv");
        using (var sw = new StreamWriter(pCue, false, utf8Bom))
        {
            sw.WriteLine("ID,Acreedor,Descripción,Original (S/),Capital Pagado (S/),Saldo Pendiente (S/),Interés Pagado (S/),Tasa (%),Inicio,Vencimiento,Días Restantes,Cuotas,Estado");
            foreach (var c in ListarCuentas())
            {
                sw.WriteLine($"{c.Id},{Esc(c.Acreedor)},{Esc(c.Descripcion)},{c.MontoOriginal.ToString("F2", CultureInfo.InvariantCulture)},{c.CapitalPagado.ToString("F2", CultureInfo.InvariantCulture)},{c.SaldoPendiente.ToString("F2", CultureInfo.InvariantCulture)},{c.InteresPagado.ToString("F2", CultureInfo.InvariantCulture)},{c.TasaInteres.ToString("F2", CultureInfo.InvariantCulture)},{c.FechaInicio},{c.FechaVencimiento},{c.DiasRestantes},{c.CuotasTexto},{c.Estado}");
            }
        }
        archivos.Add(pCue);

        return archivos;
    }

    public void CargarDatosEjemplo()
    {
        static string D(int offset) => DateTime.Today.AddDays(offset).ToString("yyyy-MM-dd");

        AgregarIngreso(new Ingreso { Fecha = D(-8), Concepto = "Quincena trabajo principal", Categoria = "Sueldo", Monto = 1450.00m, Notas = "Pago quincenal" });
        AgregarIngreso(new Ingreso { Fecha = D(-4), Concepto = "Servicio técnico PC", Categoria = "Trabajo Extra", Monto = 220.00m, Notas = "Mantenimiento" });
        AgregarIngreso(new Ingreso { Fecha = D(-1), Concepto = "Venta de accesorios", Categoria = "Ventas", Monto = 160.00m, Notas = "Pago por Yape" });

        (int offset, string cat, string desc, decimal monto)[] gastosDemo =
        [
            (-6, "Pasajes", "Micro ida y vuelta al trabajo", 12.50m),
            (-5, "Comida rápida", "Pollo broaster con papas", 18.00m),
            (-5, "Bebidas", "Gaseosa personal y agua", 7.50m),
            (-4, "Galletas", "Galletas Oreo y snack tarde", 6.00m),
            (-4, "Pasajes", "Taxi por llegar tarde", 15.00m),
            (-3, "Compras", "Audífonos bluetooth", 85.00m),
            (-3, "Comida rápida", "Hamburguesa doble", 22.00m),
            (-2, "Bebidas", "Café helado + energizante", 16.50m),
            (-2, "Galletas", "Paquete de galletas y chocolates", 9.50m),
            (-1, "Pasajes", "Corredor + mototaxi", 11.00m),
            (-1, "Compras", "Polo oferta tienda", 55.00m),
            (0, "Comida rápida", "Salchipapa", 14.00m),
            (0, "Bebidas", "Inca Kola 1L", 6.00m),
            (0, "Galletas", "Casino y wafer", 4.50m)
        ];

        foreach (var (offset, cat, desc, monto) in gastosDemo)
        {
            AgregarGasto(new Gasto
            {
                Fecha = D(offset),
                Categoria = cat,
                Descripcion = desc,
                Monto = monto,
                EsFuga = true
            });
        }

        var c1 = AgregarCuenta(new CuentaPendiente
        {
            TipoAcreedor = "Entidad",
            Acreedor = "Tarjeta de Crédito BCP",
            Descripcion = "Compras en cuotas",
            MontoOriginal = 800.00m,
            TasaInteres = 4.5m,
            FechaInicio = D(-25),
            FechaVencimiento = D(3),
            PlazoCuotas = 4
        });
        RegistrarPagoCuenta(c1, D(-10), 200.00m, 36.00m, true, "Cuota 1");

        var c2 = AgregarCuenta(new CuentaPendiente
        {
            TipoAcreedor = "Persona",
            Acreedor = "Préstamo Personal",
            Descripcion = "Emergencia familiar",
            MontoOriginal = 1200.00m,
            TasaInteres = 3.2m,
            FechaInicio = D(-40),
            FechaVencimiento = D(-2),
            PlazoCuotas = 6
        });
        RegistrarPagoCuenta(c2, D(-15), 200.00m, 38.40m, true, "Cuota 1");

        AgregarCuenta(new CuentaPendiente
        {
            TipoAcreedor = "Entidad",
            Acreedor = "Internet y Celular",
            Descripcion = "Recibo mensual",
            MontoOriginal = 130.00m,
            TasaInteres = 0.0m,
            FechaInicio = D(-15),
            FechaVencimiento = D(11),
            PlazoCuotas = 1
        });

        GuardarPresupuestos(new Dictionary<string, decimal>
        {
            ["Pasajes"] = 60.00m,
            ["Comida rápida"] = 50.00m,
            ["Bebidas"] = 35.00m,
            ["Galletas"] = 25.00m,
            ["Compras"] = 120.00m,
            ["Otros"] = 50.00m,
            ["Meta de Ahorro"] = 800.00m
        });
    }

    // ------------------------------------------------------------------
    // COLA OFFLINE Y SINCRONIZACIÓN CON CPANEL (MYSQL)
    // ------------------------------------------------------------------
    public int EnqueueSyncOperation(
        string action,
        string method,
        string? queryParams = null,
        string? payloadJson = null,
        string entityType = "",
        int localId = 0)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO sync_queue (action, method, query_params, payload_json, entity_type, local_id, created_at)
            VALUES ($action, $method, $query, $payload, $entity, $localId, $createdAt);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$action", action);
        cmd.Parameters.AddWithValue("$method", method.ToUpperInvariant());
        cmd.Parameters.AddWithValue("$query", queryParams ?? "");
        cmd.Parameters.AddWithValue("$payload", payloadJson ?? "");
        cmd.Parameters.AddWithValue("$entity", entityType ?? "");
        cmd.Parameters.AddWithValue("$localId", localId);
        cmd.Parameters.AddWithValue("$createdAt", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public List<SyncOperation> ListarColaSync()
    {
        var lista = new List<SyncOperation>();
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, action, method, query_params, payload_json, entity_type, local_id, created_at
            FROM sync_queue
            ORDER BY id ASC;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            lista.Add(new SyncOperation
            {
                Id = r.GetInt32(0),
                Action = r.GetString(1),
                Method = r.GetString(2),
                QueryParams = r.IsDBNull(3) ? "" : r.GetString(3),
                PayloadJson = r.IsDBNull(4) ? "" : r.GetString(4),
                EntityType = r.IsDBNull(5) ? "" : r.GetString(5),
                LocalId = r.IsDBNull(6) ? 0 : r.GetInt32(6),
                CreatedAt = r.IsDBNull(7) ? "" : r.GetString(7)
            });
        }
        return lista;
    }

    public int ContarColaSync()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sync_queue;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void EliminarOperacionSync(int queueId)
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM sync_queue WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", queueId);
        cmd.ExecuteNonQuery();
    }

    public void LimpiarColaSync()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM sync_queue;";
        cmd.ExecuteNonQuery();
    }

    public int ContarRegistrosLocales()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM ingresos) +
                (SELECT COUNT(*) FROM gastos) +
                (SELECT COUNT(*) FROM cuentas_pendientes);
            """;
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void EncolarTodosLosDatosLocales()
    {
        var ingresos = ListarIngresos("Todo");
        foreach (var i in ingresos)
        {
            var payload = JsonSerializer.Serialize(new
            {
                fecha = i.Fecha,
                concepto = i.Concepto,
                categoria = i.Categoria,
                monto = i.Monto,
                notas = i.Notas
            });
            EnqueueSyncOperation("ingresos", "POST", null, payload, "ingreso", i.Id);
        }

        var gastos = ListarGastos("Todo");
        foreach (var g in gastos)
        {
            var payload = JsonSerializer.Serialize(new
            {
                fecha = g.Fecha,
                categoria = g.Categoria,
                descripcion = g.Descripcion,
                monto = g.Monto,
                es_fuga = g.EsFuga
            });
            EnqueueSyncOperation("gastos", "POST", null, payload, "gasto", g.Id);
        }

        var cuentas = ListarCuentas(false);
        var pagos = ListarPagos();
        foreach (var c in cuentas)
        {
            var payloadCue = JsonSerializer.Serialize(new
            {
                tipo_acreedor = c.TipoAcreedor,
                acreedor = c.Acreedor,
                descripcion = c.Descripcion,
                monto_original = c.MontoOriginal,
                tasa_interes = c.TasaInteres,
                fecha_inicio = c.FechaInicio,
                fecha_vencimiento = c.FechaVencimiento,
                plazo_cuotas = c.PlazoCuotas,
                interes_inicial = 0m
            });
            EnqueueSyncOperation("cuentas", "POST", null, payloadCue, "cuenta", c.Id);

            foreach (var p in pagos.Where(x => x.CuentaId == c.Id).OrderBy(x => x.Fecha).ThenBy(x => x.Id))
            {
                var payloadPago = JsonSerializer.Serialize(new
                {
                    cuenta_id = c.Id,
                    fecha = p.Fecha,
                    monto_capital = p.MontoCapital,
                    monto_interes = p.MontoInteres,
                    sumar_cuota = p.MontoCapital > 0m,
                    notas = p.Notas,
                    nueva_fecha_vencimiento = ""
                });
                EnqueueSyncOperation("pago_cuenta", "POST", null, payloadPago, "pago", p.Id);
            }
        }

        var presupuestos = ObtenerPresupuestos();
        if (presupuestos.Values.Any(v => v > 0m))
        {
            var payloadPre = JsonSerializer.Serialize(new { presupuestos });
            EnqueueSyncOperation("presupuestos", "POST", null, payloadPre, "presupuesto", 0);
        }
    }

    public void ReemplazarTodoDesdeNube(
        List<Ingreso> ingresos,
        List<Gasto> gastos,
        List<CuentaPendiente> cuentas,
        List<PagoCuenta> pagos,
        Dictionary<string, decimal> presupuestos)
    {
        using var conn = OpenConnection();
        using var tx = conn.BeginTransaction();

        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = """
                DELETE FROM pagos_cuentas;
                DELETE FROM cuentas_pendientes;
                DELETE FROM gastos;
                DELETE FROM ingresos;
                DELETE FROM presupuestos;
                """;
            del.ExecuteNonQuery();
        }

        foreach (var i in ingresos)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO ingresos (id, fecha, concepto, categoria, monto, notas)
                VALUES ($id, $fecha, $concepto, $categoria, $monto, $notas);
                """;
            cmd.Parameters.AddWithValue("$id", i.Id);
            cmd.Parameters.AddWithValue("$fecha", i.Fecha.Trim());
            cmd.Parameters.AddWithValue("$concepto", i.Concepto.Trim());
            cmd.Parameters.AddWithValue("$categoria", i.Categoria.Trim());
            cmd.Parameters.AddWithValue("$monto", (double)Math.Round(i.Monto, 2));
            cmd.Parameters.AddWithValue("$notas", i.Notas.Trim());
            cmd.ExecuteNonQuery();
        }

        foreach (var g in gastos)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO gastos (id, fecha, categoria, descripcion, monto, es_fuga)
                VALUES ($id, $fecha, $categoria, $descripcion, $monto, $esFuga);
                """;
            cmd.Parameters.AddWithValue("$id", g.Id);
            cmd.Parameters.AddWithValue("$fecha", g.Fecha.Trim());
            cmd.Parameters.AddWithValue("$categoria", g.Categoria.Trim());
            cmd.Parameters.AddWithValue("$descripcion", g.Descripcion.Trim());
            cmd.Parameters.AddWithValue("$monto", (double)Math.Round(g.Monto, 2));
            cmd.Parameters.AddWithValue("$esFuga", g.EsFuga ? 1 : 0);
            cmd.ExecuteNonQuery();
        }

        var cuentaIds = new HashSet<int>();
        foreach (var c in cuentas)
        {
            cuentaIds.Add(c.Id);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO cuentas_pendientes (
                    id, tipo_acreedor, acreedor, descripcion, monto_original, tasa_interes,
                    fecha_inicio, fecha_vencimiento, plazo_cuotas, cuotas_pagadas,
                    capital_pagado, interes_pagado, estado
                )
                VALUES (
                    $id, $tipo, $acreedor, $desc, $monto, $tasa,
                    $inicio, $venc, $plazo, $cuotasPagadas,
                    $capPagado, $intPagado, $estado
                );
                """;
            cmd.Parameters.AddWithValue("$id", c.Id);
            cmd.Parameters.AddWithValue("$tipo", string.IsNullOrWhiteSpace(c.TipoAcreedor) ? "Entidad" : c.TipoAcreedor.Trim());
            cmd.Parameters.AddWithValue("$acreedor", c.Acreedor.Trim());
            cmd.Parameters.AddWithValue("$desc", c.Descripcion.Trim());
            cmd.Parameters.AddWithValue("$monto", (double)Math.Round(c.MontoOriginal, 2));
            cmd.Parameters.AddWithValue("$tasa", (double)Math.Round(c.TasaInteres, 2));
            cmd.Parameters.AddWithValue("$inicio", c.FechaInicio.Trim());
            cmd.Parameters.AddWithValue("$venc", c.FechaVencimiento.Trim());
            cmd.Parameters.AddWithValue("$plazo", Math.Max(1, c.PlazoCuotas));
            cmd.Parameters.AddWithValue("$cuotasPagadas", Math.Max(0, c.CuotasPagadas));
            cmd.Parameters.AddWithValue("$capPagado", (double)Math.Max(0m, Math.Round(c.CapitalPagado, 2)));
            cmd.Parameters.AddWithValue("$intPagado", (double)Math.Max(0m, Math.Round(c.InteresPagado, 2)));
            cmd.Parameters.AddWithValue("$estado", string.IsNullOrWhiteSpace(c.Estado) ? "Pendiente" : c.Estado.Trim());
            cmd.ExecuteNonQuery();
        }

        foreach (var p in pagos)
        {
            if (!cuentaIds.Contains(p.CuentaId)) continue;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO pagos_cuentas (id, cuenta_id, fecha, monto_capital, monto_interes, notas)
                VALUES ($id, $cid, $fecha, $cap, $inte, $notas);
                """;
            cmd.Parameters.AddWithValue("$id", p.Id);
            cmd.Parameters.AddWithValue("$cid", p.CuentaId);
            cmd.Parameters.AddWithValue("$fecha", p.Fecha.Trim());
            cmd.Parameters.AddWithValue("$cap", (double)Math.Max(0m, Math.Round(p.MontoCapital, 2)));
            cmd.Parameters.AddWithValue("$inte", (double)Math.Max(0m, Math.Round(p.MontoInteres, 2)));
            cmd.Parameters.AddWithValue("$notas", p.Notas.Trim());
            cmd.ExecuteNonQuery();
        }

        foreach (var clave in FinanceConstants.CategoriasGasto.Append("Meta de Ahorro"))
        {
            var monto = presupuestos.GetValueOrDefault(clave, 0m);
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO presupuestos (clave, monto) VALUES ($clave, $monto);";
            cmd.Parameters.AddWithValue("$clave", clave);
            cmd.Parameters.AddWithValue("$monto", (double)Math.Max(0m, Math.Round(monto, 2)));
            cmd.ExecuteNonQuery();
        }

        foreach (var kv in presupuestos)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO presupuestos (clave, monto) VALUES ($clave, $monto);";
            cmd.Parameters.AddWithValue("$clave", kv.Key);
            cmd.Parameters.AddWithValue("$monto", (double)Math.Max(0m, Math.Round(kv.Value, 2)));
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private static (string whereSql, string? paramVal) BuildFechaFilter(string columna, string periodo)
    {
        var (cond, val) = BuildFechaCondition(columna, periodo);
        return string.IsNullOrEmpty(cond) ? ("", null) : ($"WHERE {cond}", val);
    }

    private static (string condition, string? paramVal) BuildFechaCondition(string columna, string periodo)
    {
        var hoy = DateTime.Today;
        return periodo switch
        {
            "Hoy" => ($"{columna} = $fechaFiltro", hoy.ToString("yyyy-MM-dd")),
            "Últimos 7 días" => ($"{columna} >= $fechaFiltro", hoy.AddDays(-6).ToString("yyyy-MM-dd")),
            "Este mes" => ($"{columna} >= $fechaFiltro", new DateTime(hoy.Year, hoy.Month, 1).ToString("yyyy-MM-dd")),
            "Últimos 30 días" => ($"{columna} >= $fechaFiltro", hoy.AddDays(-29).ToString("yyyy-MM-dd")),
            _ => ("", null)
        };
    }

    private static decimal ScalarDecimal(SqliteConnection conn, string sql, string? fechaParam)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        if (fechaParam != null) cmd.Parameters.AddWithValue("$fechaFiltro", fechaParam);
        var val = cmd.ExecuteScalar();
        return val is null or DBNull ? 0m : Math.Round(Convert.ToDecimal(val, CultureInfo.InvariantCulture), 2);
    }
}
