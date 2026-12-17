using System.Globalization;
using System.Windows.Media;

namespace FinanzasApp.Models;

public static class FinanceConstants
{
    public static readonly CultureInfo PeruCulture = new("es-PE");

    public static readonly string[] CategoriasIngreso =
    [
        "Sueldo",
        "Trabajo Extra",
        "Ventas",
        "Freelance",
        "Bono",
        "Otros"
    ];

    public static readonly string[] CategoriasGasto =
    [
        "Pasajes",
        "Comida rápida",
        "Bebidas",
        "Galletas",
        "Compras",
        "Otros"
    ];

    public static readonly string[] CategoriasFugaPrincipal =
    [
        "Pasajes",
        "Comida rápida",
        "Bebidas",
        "Galletas",
        "Compras"
    ];

    public static readonly string[] Periodos =
    [
        "Todo",
        "Hoy",
        "Últimos 7 días",
        "Este mes",
        "Últimos 30 días"
    ];

    public static readonly Dictionary<string, string> ColoresCategoria = new()
    {
        ["Pasajes"] = "#111111",
        ["Comida rápida"] = "#2E2E2E",
        ["Bebidas"] = "#525252",
        ["Galletas"] = "#737373",
        ["Compras"] = "#9CA3AF",
        ["Otros"] = "#CBD5E1"
    };

    public static string FmtSoles(decimal valor)
    {
        var signo = valor < 0 ? "-" : "";
        return $"{signo}S/ {Math.Abs(valor).ToString("N2", CultureInfo.InvariantCulture)}";
    }

    public static SolidColorBrush BrushFromHex(string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

public class Ingreso
{
    public int Id { get; set; }
    public string Fecha { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public string Concepto { get; set; } = string.Empty;
    public string Categoria { get; set; } = "Sueldo";
    public decimal Monto { get; set; }
    public string Notas { get; set; } = string.Empty;

    public string MontoTexto => FinanceConstants.FmtSoles(Monto);
}

public class Gasto
{
    public int Id { get; set; }
    public string Fecha { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public string Categoria { get; set; } = "Pasajes";
    public string Descripcion { get; set; } = string.Empty;
    public decimal Monto { get; set; }
    public bool EsFuga { get; set; } = true;

    public string MontoTexto => FinanceConstants.FmtSoles(Monto);
    public string TipoTexto => EsFuga ? "Fuga" : "Normal";
    public SolidColorBrush CategoriaBrush =>
        FinanceConstants.BrushFromHex(
            FinanceConstants.ColoresCategoria.GetValueOrDefault(Categoria, "#94A3B8"));
}

public class CuentaPendiente
{
    public int Id { get; set; }
    public string TipoAcreedor { get; set; } = "Entidad";
    public string Acreedor { get; set; } = string.Empty;
    public string Descripcion { get; set; } = string.Empty;
    public decimal MontoOriginal { get; set; }
    public decimal TasaInteres { get; set; }
    public string FechaInicio { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public string FechaVencimiento { get; set; } = DateTime.Today.AddDays(30).ToString("yyyy-MM-dd");
    public int PlazoCuotas { get; set; } = 1;
    public int CuotasPagadas { get; set; }
    public decimal CapitalPagado { get; set; }
    public decimal InteresPagado { get; set; }
    public string Estado { get; set; } = "Pendiente";

    public decimal SaldoPendiente => Math.Max(0m, Math.Round(MontoOriginal - CapitalPagado, 2));

    public double ProgresoPct => MontoOriginal > 0
        ? Math.Min(100.0, Math.Round((double)(CapitalPagado / MontoOriginal) * 100.0, 1))
        : 0.0;

    public int DiasRestantes
    {
        get
        {
            if (DateTime.TryParseExact(FechaVencimiento, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var venc))
            {
                return (venc.Date - DateTime.Today).Days;
            }
            return 0;
        }
    }

    public string Urgencia
    {
        get
        {
            if (Estado == "Pagado") return "ok";
            if (DiasRestantes <= 0) return "vencido";
            if (DiasRestantes <= 5) return "pronto";
            return "normal";
        }
    }

    public string EstadoTiempo => Urgencia switch
    {
        "ok" => "Pagado",
        "vencido" when DiasRestantes < 0 => $"Vencido ({Math.Abs(DiasRestantes)}d)",
        "vencido" => "Vence HOY",
        "pronto" => $"En {DiasRestantes} días",
        _ => $"{DiasRestantes} días"
    };

    public string UrgenciaHex => Urgencia switch
    {
        "ok" => "#E5E5E5",
        "vencido" => "#111111",
        "pronto" => "#404040",
        _ => "#D4D4D4"
    };

    public string UrgenciaForegroundHex => Urgencia switch
    {
        "vencido" or "pronto" => "#FFFFFF",
        _ => "#111111"
    };

    public SolidColorBrush UrgenciaBrush => FinanceConstants.BrushFromHex(UrgenciaHex);
    public SolidColorBrush UrgenciaForegroundBrush => FinanceConstants.BrushFromHex(UrgenciaForegroundHex);
    public string MontoOriginalTexto => FinanceConstants.FmtSoles(MontoOriginal);
    public string SaldoPendienteTexto => FinanceConstants.FmtSoles(SaldoPendiente);
    public string CapitalPagadoTexto => FinanceConstants.FmtSoles(CapitalPagado);
    public string InteresPagadoTexto => FinanceConstants.FmtSoles(InteresPagado);
    public string TasaTexto => $"{TasaInteres:0.##}%";
    public string CuotasTexto => $"{CuotasPagadas}/{PlazoCuotas}";
    public string ProgresoTexto => $"{ProgresoPct:0}%";
    public string DetalleResumen =>
        $"Saldo: {SaldoPendienteTexto}  •  Interés pagado: {InteresPagadoTexto}  •  Cuotas: {CuotasTexto}  •  Vence: {FechaVencimiento}";
}

public class PagoCuenta
{
    public int Id { get; set; }
    public int CuentaId { get; set; }
    public string Acreedor { get; set; } = string.Empty;
    public string Fecha { get; set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public decimal MontoCapital { get; set; }
    public decimal MontoInteres { get; set; }
    public string Notas { get; set; } = string.Empty;

    public decimal Total => Math.Round(MontoCapital + MontoInteres, 2);
    public string CapitalTexto => FinanceConstants.FmtSoles(MontoCapital);
    public string InteresTexto => FinanceConstants.FmtSoles(MontoInteres);
    public string TotalTexto => FinanceConstants.FmtSoles(Total);
}

public class CategoriaFugaResumen
{
    public int Ranking { get; set; }
    public string Categoria { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public int Cantidad { get; set; }
    public double Porcentaje { get; set; }
    public double PorcentajeBarra { get; set; }
    public decimal Limite { get; set; }
    public bool Excedido => Limite > 0 && Total > Limite;
    public string ColorHex { get; set; } = "#111111";

    public SolidColorBrush ColorBrush => FinanceConstants.BrushFromHex(Excedido ? "#000000" : ColorHex);
    public SolidColorBrush CategoriaBrush => FinanceConstants.BrushFromHex(ColorHex);
    public SolidColorBrush RankingForegroundBrush =>
        FinanceConstants.BrushFromHex(ColorHex is "#9CA3AF" or "#CBD5E1" ? "#111111" : "#FFFFFF");
    public string TotalTexto => FinanceConstants.FmtSoles(Total);
    public string ConteoTexto => Cantidad == 1 ? "(1 gasto)" : $"({Cantidad} gastos)";
    public string PorcentajeTexto => $"{Porcentaje:0.0}%";
    public string LimiteTexto => Limite > 0
        ? (Excedido
            ? $"Límite {FinanceConstants.FmtSoles(Limite)} — EXCEDIDO (+{FinanceConstants.FmtSoles(Total - Limite)})"
            : $"Límite {FinanceConstants.FmtSoles(Limite)}")
        : "Sin límite configurado";
}

public class ResumenFinanciero
{
    public string Periodo { get; set; } = "Todo";
    public decimal TotalIngresos { get; set; }
    public decimal TotalGastos { get; set; }
    public decimal TotalFuga { get; set; }
    public decimal TotalPendiente { get; set; }
    public decimal TotalCapitalOriginal { get; set; }
    public decimal TotalCapitalPagadoHistorico { get; set; }
    public decimal CapitalPagadoPeriodo { get; set; }
    public decimal InteresPagado { get; set; }
    public decimal InteresPagadoHistorico { get; set; }
    public decimal BalanceNeto { get; set; }
    public double PorcentajeGastado { get; set; }
    public string MayorFugaCategoria { get; set; } = "Ninguna";
    public decimal MayorFugaMonto { get; set; }
    public decimal AhorroPotencial30 => Math.Round(TotalGastos * 0.30m, 2);
    public decimal MetaAhorro { get; set; }
    public double MetaAhorroPct { get; set; }
    public int CantidadCuentasActivas { get; set; }
    public int CuentasVencidas { get; set; }
    public int CuentasPronto { get; set; }
    public List<CategoriaFugaResumen> Categorias { get; set; } = [];
    public List<CuentaPendiente> Cuentas { get; set; } = [];
    public List<CuentaPendiente> CuentasActivas { get; set; } = [];
    public Dictionary<string, decimal> Presupuestos { get; set; } = [];
    public List<string> CategoriasExcedidas { get; set; } = [];
}

public class SyncOperation
{
    public int Id { get; set; }
    public string Action { get; set; } = string.Empty;
    public string Method { get; set; } = "POST";
    public string QueryParams { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public string EntityType { get; set; } = string.Empty;
    public int LocalId { get; set; }
    public string CreatedAt { get; set; } = string.Empty;
}
