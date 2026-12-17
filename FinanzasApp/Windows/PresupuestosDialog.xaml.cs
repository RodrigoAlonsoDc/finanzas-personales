using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using FinanzasApp.Models;

namespace FinanzasApp.Windows;

public partial class PresupuestosDialog : Window
{
    private readonly Dictionary<string, TextBox> _inputs = new();
    public Dictionary<string, decimal> Resultados { get; private set; } = new();

    public PresupuestosDialog(Dictionary<string, decimal> actuales)
    {
        InitializeComponent();

        var claves = FinanceConstants.CategoriasGasto.Append("Meta de Ahorro");
        foreach (var clave in claves)
        {
            var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });

            var isMeta = clave == "Meta de Ahorro";
            var label = new TextBlock
            {
                Text = isMeta ? "Meta de Ahorro (S/)" : $"Límite máximo — {clave} (S/)",
                Foreground = FinanceConstants.BrushFromHex("#111111"),
                FontWeight = isMeta ? FontWeights.Bold : FontWeights.SemiBold,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 0);

            var tb = new TextBox
            {
                Text = actuales.GetValueOrDefault(clave, 0m).ToString("F2", CultureInfo.InvariantCulture),
                HorizontalContentAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(tb, 1);

            grid.Children.Add(label);
            grid.Children.Add(tb);
            PanelCampos.Children.Add(grid);
            _inputs[clave] = tb;
        }
    }

    private void BtnCancelar_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void BtnGuardar_Click(object sender, RoutedEventArgs e)
    {
        var map = new Dictionary<string, decimal>();
        foreach (var kv in _inputs)
        {
            var raw = kv.Value.Text.Trim().Replace(",", ".");
            if (string.IsNullOrEmpty(raw))
            {
                map[kv.Key] = 0m;
                continue;
            }
            if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var val) || val < 0m)
            {
                MessageBox.Show($"Valor inválido en '{kv.Key}'. Usa números positivos o 0.", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            map[kv.Key] = Math.Round(val, 2);
        }

        Resultados = map;
        DialogResult = true;
    }
}
