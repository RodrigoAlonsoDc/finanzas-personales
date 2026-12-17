using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FinanzasApp.Models;

namespace FinanzasApp.Windows;

public partial class EditarRegistroDialog : Window
{
    private readonly Action _onSaveAction;

    public Ingreso? IngresoEditado { get; private set; }
    public Gasto? GastoEditado { get; private set; }
    public CuentaPendiente? CuentaEditada { get; private set; }

    public EditarRegistroDialog(Ingreso ingreso)
    {
        InitializeComponent();
        Title = "Editar Ingreso";
        TxtTitulo.Text = $"Editar Ingreso #{ingreso.Id}";

        var tbFecha = AddTextField("Fecha (AAAA-MM-DD)", ingreso.Fecha);
        var tbConcepto = AddTextField("Concepto", ingreso.Concepto);
        var cbCat = AddComboField("Categoría", FinanceConstants.CategoriasIngreso, ingreso.Categoria);
        var tbMonto = AddTextField("Monto ganado (S/)", ingreso.Monto.ToString("F2", CultureInfo.InvariantCulture));
        var tbNotas = AddTextField("Notas", ingreso.Notas);

        _onSaveAction = () =>
        {
            ValidateDate(tbFecha.Text);
            if (string.IsNullOrWhiteSpace(tbConcepto.Text)) throw new ArgumentException("El concepto es obligatorio.");
            var monto = ParsePositiveDecimal(tbMonto.Text, "Monto");
            IngresoEditado = new Ingreso
            {
                Id = ingreso.Id,
                Fecha = tbFecha.Text.Trim(),
                Concepto = tbConcepto.Text.Trim(),
                Categoria = cbCat.SelectedItem?.ToString() ?? "Otros",
                Monto = monto,
                Notas = tbNotas.Text.Trim()
            };
        };
    }

    public EditarRegistroDialog(Gasto gasto)
    {
        InitializeComponent();
        Title = "Editar Gasto";
        TxtTitulo.Text = $"Editar Gasto #{gasto.Id}";

        var tbFecha = AddTextField("Fecha (AAAA-MM-DD)", gasto.Fecha);
        var cbCat = AddComboField("Categoría", FinanceConstants.CategoriasGasto, gasto.Categoria);
        var tbDesc = AddTextField("Descripción", gasto.Descripcion);
        var tbMonto = AddTextField("Monto gastado (S/)", gasto.Monto.ToString("F2", CultureInfo.InvariantCulture));
        var chkFuga = new CheckBox
        {
            Content = "Contar como dinero perdido / fuga",
            IsChecked = gasto.EsFuga,
            Margin = new Thickness(0, 12, 0, 0)
        };
        PanelContenido.Children.Add(chkFuga);

        _onSaveAction = () =>
        {
            ValidateDate(tbFecha.Text);
            var monto = ParsePositiveDecimal(tbMonto.Text, "Monto");
            var cat = cbCat.SelectedItem?.ToString() ?? "Otros";
            GastoEditado = new Gasto
            {
                Id = gasto.Id,
                Fecha = tbFecha.Text.Trim(),
                Categoria = cat,
                Descripcion = string.IsNullOrWhiteSpace(tbDesc.Text) ? $"Gasto en {cat}" : tbDesc.Text.Trim(),
                Monto = monto,
                EsFuga = chkFuga.IsChecked == true
            };
        };
    }

    public EditarRegistroDialog(CuentaPendiente cuenta)
    {
        InitializeComponent();
        Title = "Editar Cuenta Pendiente";
        Height = 610;
        TxtTitulo.Text = $"Editar Cuenta #{cuenta.Id}";

        var cbTipo = AddComboField("Tipo de Acreedor", new[] { "Entidad", "Persona" },
            string.IsNullOrWhiteSpace(cuenta.TipoAcreedor) ? "Entidad" : cuenta.TipoAcreedor);
        var tbAcreedor = AddTextField("Acreedor / Cuenta", cuenta.Acreedor);
        var tbDesc = AddTextField("Descripción", cuenta.Descripcion);
        var tbMonto = AddTextField("Monto Original Capital (S/)", cuenta.MontoOriginal.ToString("F2", CultureInfo.InvariantCulture));
        var tbTasa = AddTextField("Tasa de Interés (%)", cuenta.TasaInteres.ToString("F2", CultureInfo.InvariantCulture));
        var tbInicio = AddTextField("Fecha Inicio (AAAA-MM-DD)", cuenta.FechaInicio);
        var tbVenc = AddTextField("Fecha Vencimiento (AAAA-MM-DD)", cuenta.FechaVencimiento);
        var tbCuotas = AddTextField("N° de Cuotas", cuenta.PlazoCuotas.ToString(CultureInfo.InvariantCulture));

        _onSaveAction = () =>
        {
            if (string.IsNullOrWhiteSpace(tbAcreedor.Text)) throw new ArgumentException("El acreedor es obligatorio.");
            var monto = ParsePositiveDecimal(tbMonto.Text, "Monto Original");
            var tasa = ParseNonNegativeDecimal(tbTasa.Text, "Tasa de Interés");
            ValidateDate(tbInicio.Text);
            ValidateDate(tbVenc.Text);
            if (!int.TryParse(tbCuotas.Text.Trim(), out var cuotas) || cuotas < 1)
                throw new ArgumentException("N° de cuotas debe ser 1 o mayor.");

            CuentaEditada = new CuentaPendiente
            {
                Id = cuenta.Id,
                TipoAcreedor = cbTipo.SelectedItem?.ToString() ?? "Entidad",
                Acreedor = tbAcreedor.Text.Trim(),
                Descripcion = tbDesc.Text.Trim(),
                MontoOriginal = monto,
                TasaInteres = tasa,
                FechaInicio = tbInicio.Text.Trim(),
                FechaVencimiento = tbVenc.Text.Trim(),
                PlazoCuotas = cuotas
            };
        };
    }

    private TextBox AddTextField(string label, string initialValue)
    {
        PanelContenido.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = FinanceConstants.BrushFromHex("#525252"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 4)
        });
        var tb = new TextBox { Text = initialValue };
        PanelContenido.Children.Add(tb);
        return tb;
    }

    private ComboBox AddComboField(string label, IEnumerable<string> items, string selected)
    {
        PanelContenido.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = FinanceConstants.BrushFromHex("#525252"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 8, 0, 4)
        });
        var cb = new ComboBox { ItemsSource = items, SelectedItem = selected };
        PanelContenido.Children.Add(cb);
        return cb;
    }

    private void BtnCancelar_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void BtnGuardar_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _onSaveAction();
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Validación", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void ValidateDate(string value)
    {
        if (!DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _))
        {
            throw new ArgumentException($"Fecha inválida '{value}'. Usa el formato AAAA-MM-DD.");
        }
    }

    private static decimal ParsePositiveDecimal(string raw, string fieldName)
    {
        var clean = raw.Trim().Replace(",", ".");
        if (!decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out var val) || val <= 0m)
            throw new ArgumentException($"'{fieldName}' debe ser un número mayor a 0.");
        return Math.Round(val, 2);
    }

    private static decimal ParseNonNegativeDecimal(string raw, string fieldName)
    {
        var clean = raw.Trim().Replace(",", ".");
        if (string.IsNullOrEmpty(clean)) return 0m;
        if (!decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out var val) || val < 0m)
            throw new ArgumentException($"'{fieldName}' debe ser 0 o mayor.");
        return Math.Round(val, 2);
    }
}
