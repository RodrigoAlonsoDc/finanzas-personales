using System.Globalization;
using System.Windows;
using FinanzasApp.Models;

namespace FinanzasApp.Windows;

public partial class PagoCuentaDialog : Window
{
    private readonly CuentaPendiente _cuenta;

    public string FechaPago { get; private set; } = DateTime.Today.ToString("yyyy-MM-dd");
    public decimal MontoCapital { get; private set; }
    public decimal MontoInteres { get; private set; }
    public bool SumarCuota { get; private set; } = true;
    public string Notas { get; private set; } = string.Empty;
    public string? NuevaFechaVencimiento { get; private set; }

    public PagoCuentaDialog(CuentaPendiente cuenta)
    {
        InitializeComponent();
        _cuenta = cuenta;

        TxtTitulo.Text = $"Abono a: {cuenta.Acreedor}";
        TxtInfo.Text = $"Saldo pendiente: {cuenta.SaldoPendienteTexto}  •  Tasa: {cuenta.TasaTexto}  •  Cuotas: {cuenta.CuotasTexto}";

        var cuotasRestantes = Math.Max(1, cuenta.PlazoCuotas - cuenta.CuotasPagadas);
        var capSugerido = Math.Round(cuenta.SaldoPendiente / cuotasRestantes, 2);
        var intSugerido = Math.Round(cuenta.SaldoPendiente * (cuenta.TasaInteres / 100m), 2);

        TxtFecha.Text = DateTime.Today.ToString("yyyy-MM-dd");
        TxtCapital.Text = capSugerido.ToString("F2", CultureInfo.InvariantCulture);
        TxtInteres.Text = intSugerido.ToString("F2", CultureInfo.InvariantCulture);
        TxtNuevoVenc.Text = cuenta.FechaVencimiento;
    }

    private void BtnMas30Dias_Click(object sender, RoutedEventArgs e)
    {
        if (DateTime.TryParseExact(TxtNuevoVenc.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt))
        {
            TxtNuevoVenc.Text = dt.AddDays(30).ToString("yyyy-MM-dd");
        }
        else
        {
            TxtNuevoVenc.Text = DateTime.Today.AddDays(30).ToString("yyyy-MM-dd");
        }
    }

    private void BtnCancelar_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void BtnGuardar_Click(object sender, RoutedEventArgs e)
    {
        if (!DateTime.TryParseExact(TxtFecha.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
        {
            MessageBox.Show("Ingresa una fecha válida en formato AAAA-MM-DD.", "Fecha inválida",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!TryParseMonto(TxtCapital.Text, out var cap) || !TryParseMonto(TxtInteres.Text, out var inte))
        {
            MessageBox.Show("Ingresa montos numéricos válidos (0 o mayor).", "Monto inválido",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (cap == 0m && inte == 0m)
        {
            MessageBox.Show("El monto de capital o de interés debe ser mayor a 0.", "Monto requerido",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var nuevoVenc = TxtNuevoVenc.Text.Trim();
        if (!string.IsNullOrEmpty(nuevoVenc) &&
            !DateTime.TryParseExact(nuevoVenc, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
        {
            MessageBox.Show("La nueva fecha de vencimiento debe estar en formato AAAA-MM-DD.", "Fecha inválida",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        FechaPago = TxtFecha.Text.Trim();
        MontoCapital = cap;
        MontoInteres = inte;
        SumarCuota = ChkSumarCuota.IsChecked == true;
        Notas = TxtNotas.Text.Trim();
        NuevaFechaVencimiento = string.IsNullOrWhiteSpace(nuevoVenc) ? _cuenta.FechaVencimiento : nuevoVenc;

        DialogResult = true;
    }

    private static bool TryParseMonto(string text, out decimal valor)
    {
        var clean = text.Trim().Replace(",", ".");
        if (string.IsNullOrEmpty(clean))
        {
            valor = 0m;
            return true;
        }
        return decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out valor) && valor >= 0m;
    }
}
