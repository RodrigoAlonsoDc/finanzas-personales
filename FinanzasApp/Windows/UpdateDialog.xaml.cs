using System.Diagnostics;
using System.IO;
using System.Windows;
using FinanzasApp.Services;

namespace FinanzasApp.Windows;

public partial class UpdateDialog : Window
{
    private readonly AppUpdateService _updater;
    private readonly UpdateInfo _info;
    private CancellationTokenSource? _cts;

    public UpdateDialog(AppUpdateService updater, UpdateInfo info)
    {
        InitializeComponent();
        _updater = updater;
        _info = info;

        TxtBadgeVersion.Text = $"NUEVA VERSIÓN v{info.LatestVersion}";
        TxtTitulo.Text = string.IsNullOrWhiteSpace(info.Title)
            ? $"Actualización v{info.LatestVersion} lista"
            : info.Title;
        TxtVersiones.Text = $"Instalada: v{info.CurrentVersion}  →  Disponible: v{info.LatestVersion}  (tus datos locales se conservan intactos)";
        TxtNotas.Text = info.ReleaseNotes;
        BtnAbrirGitHub.Visibility = string.IsNullOrWhiteSpace(info.ReleasePageUrl) ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void BtnActualizar_Click(object sender, RoutedEventArgs e)
    {
        BtnActualizar.IsEnabled = false;
        BtnAbrirGitHub.IsEnabled = false;
        BtnMasTarde.Content = "Cancelar";
        PanelProgreso.Visibility = Visibility.Visible;
        TxtEstadoDescarga.Text = "Descargando desde GitHub Releases...";
        BarDescarga.Value = 0;

        _cts = new CancellationTokenSource();
        var workDir = Path.Combine(Path.GetTempPath(), $"FinanzasApp_Update_{_info.LatestVersion}_{Guid.NewGuid():N}");

        try
        {
            var progress = new Progress<double>(pct =>
            {
                BarDescarga.Value = pct;
                TxtEstadoDescarga.Text = pct < 100.0
                    ? $"Descargando actualización... {pct:0}%"
                    : "Verificando seguridad SHA-256 y extrayendo archivos...";
            });

            var extractedDir = await _updater.DownloadAndVerifyUpdateAsync(_info, workDir, progress, _cts.Token);

            TxtEstadoDescarga.Text = "Aplicando actualización y reiniciando...";
            AppUpdateService.LaunchUpdaterAndExit(extractedDir);
            Application.Current.Shutdown();
        }
        catch (OperationCanceledException)
        {
            PanelProgreso.Visibility = Visibility.Collapsed;
            BtnActualizar.IsEnabled = true;
            BtnAbrirGitHub.IsEnabled = true;
            BtnMasTarde.Content = "Más tarde";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"No se pudo completar la actualización:\n{ex.Message}",
                "Error al actualizar",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            PanelProgreso.Visibility = Visibility.Collapsed;
            BtnActualizar.IsEnabled = true;
            BtnAbrirGitHub.IsEnabled = true;
            BtnMasTarde.Content = "Más tarde";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void BtnAbrirGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_info.ReleasePageUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_info.ReleasePageUrl) { UseShellExecute = true });
        }
        catch
        {
            // Ignorar si no hay navegador predeterminado
        }
    }

    private void BtnMasTarde_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null)
        {
            _cts.Cancel();
            return;
        }
        Close();
    }
}
