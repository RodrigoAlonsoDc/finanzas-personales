using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FinanzasApp.Data;
using FinanzasApp.Services;

namespace FinanzasApp.Windows;

public partial class SyncConfigDialog : Window
{
    private readonly FinanceRepository _repo;
    private readonly CloudSyncService _sync;
    private readonly AppUpdateService _updater;
    private bool _modoRegistro;

    public bool HuboSincronizacion { get; private set; }

    public SyncConfigDialog(FinanceRepository repo, CloudSyncService sync, AppUpdateService updater)
    {
        InitializeComponent();
        _repo = repo;
        _sync = sync;
        _updater = updater;

        TxtUrl.Text = string.IsNullOrWhiteSpace(_sync.Config.ServerUrl)
            ? "https://finanzas.mrmendz.com.pe"
            : _sync.Config.ServerUrl;
        TxtNombre.Text = _sync.Config.Usuario;
        TxtEmail.Text = _sync.Config.Email;
        TxtGitHubRepo.Text = AppUpdateService.ResolveGitHubRepo(_sync.Config);
        TxtVersionActual.Text = $"v{_updater.CurrentVersion}";

        SetModoRegistro(false);
        ActualizarEstadoUi();
    }

    private void SetModoRegistro(bool registro)
    {
        _modoRegistro = registro;
        PanelNombre.Visibility = registro ? Visibility.Visible : Visibility.Collapsed;

        var activeBg = new SolidColorBrush(Color.FromRgb(17, 17, 17));
        var activeFg = Brushes.White;
        var inactiveBg = Brushes.Transparent;
        var inactiveFg = new SolidColorBrush(Color.FromRgb(82, 82, 82));

        BtnTabLogin.Background = registro ? inactiveBg : activeBg;
        BtnTabLogin.Foreground = registro ? inactiveFg : activeFg;
        BtnTabRegister.Background = registro ? activeBg : inactiveBg;
        BtnTabRegister.Foreground = registro ? activeFg : inactiveFg;

        BtnConectar.Content = registro ? "Crear Cuenta" : "Iniciar Sesión";
        TxtMensaje.Text = "";
    }

    private void BtnTabLogin_Click(object sender, RoutedEventArgs e) => SetModoRegistro(false);
    private void BtnTabRegister_Click(object sender, RoutedEventArgs e) => SetModoRegistro(true);

    private void ActualizarEstadoUi()
    {
        var pendientes = _sync.Pendientes;
        if (_sync.EstaConectado)
        {
            BoxEstado.Background = new SolidColorBrush(Color.FromRgb(240, 253, 244));
            BoxEstado.BorderBrush = new SolidColorBrush(Color.FromRgb(22, 163, 74));
            var rolTag = _sync.Config.Rol == "admin" ? " • Admin" : "";
            TxtEstadoTitulo.Text = $"✓ {_sync.Config.Usuario} ({_sync.Config.Email}){rolTag}";

            var ultima = "Aún sin sincronizar";
            if (!string.IsNullOrWhiteSpace(_sync.Config.LastSyncUtc) &&
                DateTime.TryParse(_sync.Config.LastSyncUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dtUtc))
            {
                ultima = $"Última sync: {dtUtc.ToLocalTime():dd/MM/yyyy HH:mm:ss}";
            }

            TxtEstadoDetalle.Text = $"{_sync.Config.ServerUrl}\n{ultima}  •  Pendientes en cola: {pendientes}";
            BtnSyncAhora.Visibility = Visibility.Visible;
            BtnDesconectar.Visibility = Visibility.Visible;
        }
        else
        {
            BoxEstado.Background = new SolidColorBrush(Color.FromRgb(245, 245, 245));
            BoxEstado.BorderBrush = new SolidColorBrush(Color.FromRgb(17, 17, 17));
            TxtEstadoTitulo.Text = "Modo solo local (sin sesión iniciada)";
            TxtEstadoDetalle.Text = "Inicia sesión o crea tu cuenta en cPanel para sincronizar tus finanzas entre PC y celular.";
            BtnSyncAhora.Visibility = Visibility.Collapsed;
            BtnDesconectar.Visibility = Visibility.Collapsed;
        }
    }

    private void SetBusy(bool busy, string mensaje = "")
    {
        BtnConectar.IsEnabled = !busy;
        BtnSyncAhora.IsEnabled = !busy;
        BtnDesconectar.IsEnabled = !busy;
        BtnTabLogin.IsEnabled = !busy;
        BtnTabRegister.IsEnabled = !busy;
        TxtUrl.IsEnabled = !busy;
        TxtNombre.IsEnabled = !busy;
        TxtEmail.IsEnabled = !busy;
        TxtPassword.IsEnabled = !busy;
        TxtMensaje.Text = mensaje;
    }

    private async void BtnConectar_Click(object sender, RoutedEventArgs e)
    {
        var eraNuevo = !_sync.EstaConectado;
        SetBusy(true, _modoRegistro ? "Creando cuenta en cPanel..." : "Iniciando sesión en cPanel...");

        try
        {
            var (ok, msg) = _modoRegistro
                ? await _sync.RegisterAsync(TxtUrl.Text, TxtNombre.Text, TxtEmail.Text, TxtPassword.Password)
                : await _sync.LoginAsync(TxtUrl.Text, TxtEmail.Text, TxtPassword.Password);

            if (!ok)
            {
                TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                SetBusy(false, msg);
                return;
            }

            TxtPassword.Clear();

            // Si es primera vinculación desde modo local con datos previos, preguntar qué hacer con esos datos
            if (eraNuevo && _repo.ContarColaSync() == 0)
            {
                var locales = _repo.ContarRegistrosLocales();
                if (locales > 0)
                {
                    var resp = MessageBox.Show(
                        $"Tienes {locales} registros locales guardados en esta PC.\n\n" +
                        "• Presiona SÍ para subir tus registros locales a esta cuenta en cPanel.\n" +
                        "• Presiona NO para descargar directamente los datos de esta cuenta desde cPanel.",
                        "Datos locales detectados",
                        MessageBoxButton.YesNoCancel,
                        MessageBoxImage.Question);

                    if (resp == MessageBoxResult.Cancel)
                    {
                        TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                        ActualizarEstadoUi();
                        SetBusy(false, "Sesión iniciada. Presiona 'Sincronizar' cuando quieras.");
                        return;
                    }

                    if (resp == MessageBoxResult.Yes)
                    {
                        _repo.EncolarTodosLosDatosLocales();
                    }
                }
            }

            SetBusy(true, "Sincronizando datos con cPanel MySQL...");
            var res = await _sync.SincronizarAsync();
            ActualizarEstadoUi();

            if (res.Success)
            {
                HuboSincronizacion = true;
                TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                SetBusy(false, "✓ " + res.Message);
            }
            else
            {
                TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                SetBusy(false, res.Message);
            }
        }
        catch (Exception ex)
        {
            TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            SetBusy(false, $"Error inesperado: {ex.Message}");
        }
    }

    private async void BtnSyncAhora_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true, "Sincronizando con cPanel...");
        try
        {
            var res = await _sync.SincronizarAsync();
            ActualizarEstadoUi();

            if (res.Success)
            {
                HuboSincronizacion = true;
                TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                SetBusy(false, "✓ " + res.Message);
            }
            else
            {
                TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
                SetBusy(false, res.Message);
            }
        }
        catch (Exception ex)
        {
            TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28));
            SetBusy(false, $"Error: {ex.Message}");
        }
    }

    private void BtnDesconectar_Click(object sender, RoutedEventArgs e)
    {
        var pend = _sync.Pendientes;
        var extra = pend > 0
            ? $"\n\nTienes {pend} movimiento(s) pendiente(s) por subir que se limpiarán de la cola si cambias de cuenta."
            : "";
        var resp = MessageBox.Show(
            $"¿Cerrar la sesión de {_sync.Config.Usuario} en esta PC?{extra}",
            "Cerrar Sesión",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (resp == MessageBoxResult.Yes)
        {
            _sync.Desconectar(limpiarCola: true);
            ActualizarEstadoUi();
            TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(82, 82, 82));
            TxtMensaje.Text = "Sesión cerrada. Puedes iniciar sesión con otra cuenta o usar modo local.";
        }
    }

    private async void BtnBuscarUpdate_Click(object sender, RoutedEventArgs e)
    {
        var repoTxt = TxtGitHubRepo.Text.Trim();
        if (!string.IsNullOrWhiteSpace(repoTxt))
        {
            _sync.GuardarGitHubRepo(repoTxt);
        }

        var resolved = AppUpdateService.ResolveGitHubRepo(_sync.Config);
        BtnBuscarUpdate.IsEnabled = false;
        TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(17, 17, 17));
        TxtMensaje.Text = "Buscando actualizaciones en GitHub Releases...";

        try
        {
            var res = await _updater.CheckForUpdatesAsync(resolved);
            if (res.HasUpdate && res.Update != null)
            {
                TxtMensaje.Foreground = new SolidColorBrush(Color.FromRgb(22, 163, 74));
                TxtMensaje.Text = res.Message;
                var updDlg = new UpdateDialog(_updater, res.Update) { Owner = this };
                updDlg.ShowDialog();
            }
            else
            {
                TxtMensaje.Foreground = new SolidColorBrush(res.Success ? Color.FromRgb(22, 163, 74) : Color.FromRgb(185, 28, 28));
                TxtMensaje.Text = res.Message;
            }
        }
        finally
        {
            BtnBuscarUpdate.IsEnabled = true;
        }
    }

    private void BtnCerrar_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(TxtGitHubRepo.Text))
        {
            _sync.GuardarGitHubRepo(TxtGitHubRepo.Text);
        }
        DialogResult = HuboSincronizacion;
        Close();
    }
}
