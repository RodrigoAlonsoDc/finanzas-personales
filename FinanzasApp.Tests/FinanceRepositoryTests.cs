using System.IO;
using FinanzasApp.Data;
using FinanzasApp.Models;
using Xunit;

namespace FinanzasApp.Tests;

public class FinanceRepositoryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly FinanceRepository _repo;

    public FinanceRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "FinanzasAppTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _repo = new FinanceRepository(Path.Combine(_tempDir, "test_finanzas.db"));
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
    public void Ingresos_CrudCompleto_CalculaTotales()
    {
        var id = _repo.AgregarIngreso(new Ingreso
        {
            Fecha = DateTime.Today.ToString("yyyy-MM-dd"),
            Concepto = "Sueldo mensual",
            Categoria = "Sueldo",
            Monto = 2500.00m,
            Notas = "Quincena + cierre"
        });

        Assert.True(id > 0);
        var lista = _repo.ListarIngresos();
        Assert.Single(lista);
        Assert.Equal(2500.00m, lista[0].Monto);

        lista[0].Monto = 2750.50m;
        lista[0].Concepto = "Sueldo actualizado";
        _repo.ActualizarIngreso(lista[0]);

        var updated = _repo.ListarIngresos();
        Assert.Equal(2750.50m, updated[0].Monto);
        Assert.Equal("Sueldo actualizado", updated[0].Concepto);

        _repo.EliminarIngreso(id);
        Assert.Empty(_repo.ListarIngresos());
    }

    [Fact]
    public void GastosFuga_CategoriasYPresupuestosExcedidos()
    {
        var hoy = DateTime.Today.ToString("yyyy-MM-dd");
        _repo.AgregarGasto(new Gasto { Fecha = hoy, Categoria = "Pasajes", Descripcion = "Micro", Monto = 20m });
        _repo.AgregarGasto(new Gasto { Fecha = hoy, Categoria = "Comida rápida", Descripcion = "Broaster", Monto = 35m });
        _repo.AgregarGasto(new Gasto { Fecha = hoy, Categoria = "Bebidas", Descripcion = "Gaseosa", Monto = 12m });
        _repo.AgregarGasto(new Gasto { Fecha = hoy, Categoria = "Galletas", Descripcion = "Oreo", Monto = 15m });
        var idCompra = _repo.AgregarGasto(new Gasto { Fecha = hoy, Categoria = "Compras", Descripcion = "Polera", Monto = 90m });

        _repo.GuardarPresupuestos(new Dictionary<string, decimal>
        {
            ["Comida rápida"] = 30m,
            ["Pasajes"] = 50m,
            ["Meta de Ahorro"] = 500m
        });

        var resumen = _repo.ObtenerResumen("Todo");
        Assert.Equal(172m, resumen.TotalGastos);
        Assert.Equal("Compras", resumen.MayorFugaCategoria);
        Assert.Contains("Comida rápida", resumen.CategoriasExcedidas);
        Assert.DoesNotContain("Pasajes", resumen.CategoriasExcedidas);

        var soloComida = _repo.ListarGastos("Todo", "Comida rápida");
        Assert.Single(soloComida);

        // Editar compra
        var compra = _repo.ListarGastos("Todo", "Compras").Single();
        compra.Monto = 100m;
        _repo.ActualizarGasto(compra);
        Assert.Equal(182m, _repo.ObtenerResumen("Todo").TotalGastos);

        _repo.EliminarGasto(idCompra);
        Assert.Equal(82m, _repo.ObtenerResumen("Todo").TotalGastos);
    }

    [Fact]
    public void CuentasPendientes_PagosCapitalInteresYVencimiento()
    {
        var hoy = DateTime.Today;
        var cid = _repo.AgregarCuenta(new CuentaPendiente
        {
            Acreedor = "Tarjeta BCP",
            Descripcion = "Cuotas laptop",
            MontoOriginal = 1000m,
            TasaInteres = 4.0m,
            FechaInicio = hoy.AddDays(-20).ToString("yyyy-MM-dd"),
            FechaVencimiento = hoy.AddDays(3).ToString("yyyy-MM-dd"),
            PlazoCuotas = 2
        });

        // Primer pago parcial + mover vencimiento +30 días
        var nuevoVenc = hoy.AddDays(33).ToString("yyyy-MM-dd");
        _repo.RegistrarPagoCuenta(cid, hoy.ToString("yyyy-MM-dd"), 500m, 40m, true, "Cuota 1", nuevoVenc);

        var cuenta = _repo.ListarCuentas().Single();
        Assert.Equal("Parcial", cuenta.Estado);
        Assert.Equal(500m, cuenta.SaldoPendiente);
        Assert.Equal(40m, cuenta.InteresPagado);
        Assert.Equal(1, cuenta.CuotasPagadas);
        Assert.Equal(nuevoVenc, cuenta.FechaVencimiento);
        Assert.Equal(50.0, cuenta.ProgresoPct);

        // Segundo pago liquida la deuda
        _repo.RegistrarPagoCuenta(cid, hoy.ToString("yyyy-MM-dd"), 500m, 20m, true, "Cuota 2");
        cuenta = _repo.ListarCuentas().Single();
        Assert.Equal("Pagado", cuenta.Estado);
        Assert.Equal(0m, cuenta.SaldoPendiente);
        Assert.Equal(60m, cuenta.InteresPagado);
        Assert.Equal(2, _repo.ListarPagos(cid).Count);
    }

    [Fact]
    public void DatosEjemplo_Y_ExportarCsv_FuncionanCorrectamente()
    {
        _repo.CargarDatosEjemplo();
        var resumen = _repo.ObtenerResumen("Todo");

        Assert.Equal(1830m, resumen.TotalIngresos);
        Assert.Equal(282.50m, resumen.TotalGastos);
        Assert.Equal(1730m, resumen.TotalPendiente);
        Assert.Equal(74.40m, resumen.InteresPagado);
        Assert.Equal(1073.10m, resumen.BalanceNeto);

        var csvDir = Path.Combine(_tempDir, "csv_out");
        var archivos = _repo.ExportarCsv(csvDir);
        Assert.Equal(3, archivos.Count);
        foreach (var path in archivos)
        {
            Assert.True(File.Exists(path));
            Assert.True(new FileInfo(path).Length > 20);
        }
    }
}
