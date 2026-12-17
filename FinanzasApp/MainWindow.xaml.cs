using System.Globalization;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using FinanzasApp.Data;
using FinanzasApp.Models;
using FinanzasApp.Services;
using FinanzasApp.Windows;
using Microsoft.Win32;

namespace FinanzasApp;

public partial class MainWindow : Window
{
    private readonly FinanceRepository _repo;
    private readonly CloudSyncService _sync;
    private readonly AppUpdateService _updater;
    private readonly DispatcherTimer _syncTimer;
    private readonly DispatcherTimer _pillHideTimer;
    private readonly string _imagenesDir;
    private bool _isInitializing = true;
    private bool _authExpirada;
    private UpdateInfo? _actualizacionPendiente;
    private string _areaActual = "menu";
    private string _vistaIngresosActual = "submenu";
    private string _categoriaIngresoSeleccionada = "Sueldo";
    private string _vistaGastosActual = "submenu";
    private string _categoriaGastoSeleccionada = "Pasajes";
    private string _vistaCuentasActual = "submenu";
    private string _tipoAcreedorSeleccionado = "Entidad";
    private string _ultimoTipoGuardado = "gasto";
    private DateTime _overlayGuardadoMostradoEn = DateTime.MinValue;
    private DateTime _ultimaAutoSync = DateTime.MinValue;

    private static readonly string[] ExtensionesImagen = [".png", ".jpg", ".jpeg", ".bmp", ".webp"];

    public MainWindow()
    {
        InitializeComponent();
        _repo = new FinanceRepository();
        _sync = new CloudSyncService(_repo);
        _updater = new AppUpdateService();
        _imagenesDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Imagenes");
        Directory.CreateDirectory(_imagenesDir);

        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _syncTimer.Tick += (_, _) =>
        {
            if (_sync.EstaConectado && !_sync.IsSyncing && !_authExpirada &&
                CloudSyncService.HayRedDisponible() && _sync.Pendientes > 0)
            {
                _ = SincronizarEnSegundoPlanoAsync();
            }
        };

        _pillHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2600) };
        _pillHideTimer.Tick += (_, _) =>
        {
            _pillHideTimer.Stop();
            if (_sync.EstaConectado && !_sync.IsSyncing && _sync.Pendientes == 0 && !_authExpirada && CloudSyncService.HayRedDisponible())
            {
                SyncPillBorder.Visibility = Visibility.Collapsed;
            }
        };

        _sync.SyncStatusChanged += OnSyncStatusChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;

        InitControls();
        CargarTodasLasImagenesMenu();
        _isInitializing = false;
        RefrescarTodo();
        MostrarMenuInicio();
        ActualizarPastillaSync(null);
        _syncTimer.Start();

        if (_sync.EstaConectado && CloudSyncService.HayRedDisponible())
        {
            _ = SincronizarEnSegundoPlanoAsync();
        }

        _ = BuscarActualizacionSilenciosaAsync();
    }

    private void InitControls()
    {
        var hoy = DateTime.Today.ToString("yyyy-MM-dd");

        CbPeriodo.ItemsSource = FinanceConstants.Periodos;
        CbPeriodo.SelectedIndex = 0;

        // Ingresos
        TxtIngFecha.Text = hoy;
        TxtIngFecha.IsEnabled = false;
        ChkIngFechaAuto.IsChecked = true;

        // Gastos
        TxtGasFecha.Text = hoy;
        TxtGasFecha.IsEnabled = false;
        ChkFechaAuto.IsChecked = true;

        CbFiltroGasCat.ItemsSource = new[] { "Todas" }.Concat(FinanceConstants.CategoriasGasto).ToList();
        CbFiltroGasCat.SelectedIndex = 0;

        // Cuentas
        TxtCueInicio.Text = hoy;
        TxtCueInicio.IsEnabled = false;
        ChkCueFechaAuto.IsChecked = true;
        TxtCueVenc.Text = DateTime.Today.AddDays(30).ToString("yyyy-MM-dd");
    }

    private string PeriodoSeleccionado => CbPeriodo.SelectedItem?.ToString() ?? "Todo";

    // ------------------------------------------------------------------
    // MOTOR DE ANIMACIONES FLUIDAS (60 FPS WPF)
    // ------------------------------------------------------------------
    private static void AnimarEntrada(UIElement elemento, double desdeY = 18, int duracionMs = 220)
    {
        if (elemento.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            elemento.RenderTransform = tt;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(duracionMs)) { EasingFunction = ease };
        var slide = new DoubleAnimation(desdeY, 0, TimeSpan.FromMilliseconds(duracionMs)) { EasingFunction = ease };

        elemento.BeginAnimation(OpacityProperty, fade);
        tt.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void MostrarAlertaGuardadoAnimada(string tipo, string textoBtnOtro, string detalle, string subtitulo)
    {
        _ultimoTipoGuardado = tipo;
        BtnSiguienteRegistrarOtro.Content = textoBtnOtro;
        TxtOverlayGastoDetalle.Text = detalle;
        TxtSiguientePasoSub.Text = subtitulo;
        _overlayGuardadoMostradoEn = DateTime.UtcNow;

        OverlayGastoGuardado.Opacity = 0;
        OverlayGastoGuardado.Visibility = Visibility.Visible;

        // 1) Fade rápido del fondo verde
        OverlayGastoGuardado.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

        // 2) Rebote (pop) del círculo blanco
        var popEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 };
        var scaleX = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(340)) { EasingFunction = popEase };
        var scaleY = new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(340)) { EasingFunction = popEase };
        CheckCircleScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleX);
        CheckCircleScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleY);

        // 3) Trazado animado del Check ✓ (línea por línea)
        CheckPath.StrokeDashOffset = 11;
        var drawCheck = new DoubleAnimation(11, 0, TimeSpan.FromMilliseconds(360))
        {
            BeginTime = TimeSpan.FromMilliseconds(110),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        CheckPath.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, drawCheck);

        // 4) Deslizamiento suave del texto
        OverlayTextStack.Opacity = 0;
        OverlayTextTranslate.Y = 18;
        var textEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        OverlayTextStack.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
            {
                BeginTime = TimeSpan.FromMilliseconds(140),
                EasingFunction = textEase
            });
        OverlayTextTranslate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(260))
            {
                BeginTime = TimeSpan.FromMilliseconds(140),
                EasingFunction = textEase
            });

        // 5) Pulso sutil del mensaje inferior
        TxtOverlayHint.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(850))
            {
                BeginTime = TimeSpan.FromMilliseconds(420),
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            });
    }

    private void AnimarCardSiguientePaso()
    {
        OverlaySiguientePasoGasto.Opacity = 0;
        OverlaySiguientePasoGasto.Visibility = Visibility.Visible;

        OverlaySiguientePasoGasto.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));

        var popEase = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };
        CardSiguienteScale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.88, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = popEase });
        CardSiguienteScale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.88, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = popEase });
    }

    // ------------------------------------------------------------------
    // NAVEGACIÓN: MENÚ PRINCIPAL (SOLO 4 CUADROS) <-> ÁREAS COMPLETAS
    // ------------------------------------------------------------------
    private void MostrarMenuInicio()
    {
        _areaActual = "menu";
        _vistaIngresosActual = "submenu";
        _vistaGastosActual = "submenu";
        _vistaCuentasActual = "submenu";
        OverlayGastoGuardado.Visibility = Visibility.Collapsed;
        OverlaySiguientePasoGasto.Visibility = Visibility.Collapsed;

        BottomNavBar.Visibility = Visibility.Collapsed;
        ViewMenuInicio.Visibility = Visibility.Visible;
        ViewResumen.Visibility = Visibility.Collapsed;
        ViewIngresos.Visibility = Visibility.Collapsed;
        ViewGastos.Visibility = Visibility.Collapsed;
        ViewCuentas.Visibility = Visibility.Collapsed;

        AnimarEntrada(ViewMenuInicio, desdeY: -12, duracionMs: 210);
    }

    private void AbrirArea(string area)
    {
        _areaActual = area;
        BottomNavBar.Visibility = Visibility.Visible;
        AnimarEntrada(BottomNavBar, desdeY: 14, duracionMs: 200);

        ViewMenuInicio.Visibility = Visibility.Collapsed;
        ViewResumen.Visibility = area == "resumen" ? Visibility.Visible : Visibility.Collapsed;
        ViewIngresos.Visibility = area == "ingresos" ? Visibility.Visible : Visibility.Collapsed;
        ViewGastos.Visibility = area == "gastos" ? Visibility.Visible : Visibility.Collapsed;
        ViewCuentas.Visibility = area == "cuentas" ? Visibility.Visible : Visibility.Collapsed;

        BtnVolverAtras.ToolTip = "Volver al Menú Principal";

        if (area == "resumen")
        {
            AnimarEntrada(ViewResumen, desdeY: 18, duracionMs: 220);
        }
        else if (area == "ingresos")
        {
            MostrarSubVistaIngresos("submenu");
        }
        else if (area == "gastos")
        {
            MostrarSubVistaGastos("submenu");
        }
        else if (area == "cuentas")
        {
            MostrarSubVistaCuentas("submenu");
        }

        RefrescarTodo();
    }

    private void MostrarSubVistaIngresos(string subVista)
    {
        _vistaIngresosActual = subVista;
        IngresosSubMenu.Visibility = subVista == "submenu" ? Visibility.Visible : Visibility.Collapsed;
        IngresosElegirCategoria.Visibility = subVista == "categorias" ? Visibility.Visible : Visibility.Collapsed;
        IngresosPanelRegistrar.Visibility = subVista == "registrar" ? Visibility.Visible : Visibility.Collapsed;
        IngresosPanelHistorial.Visibility = subVista == "historial" ? Visibility.Visible : Visibility.Collapsed;

        if (subVista == "submenu")
        {
            BtnVolverAtras.ToolTip = "Volver al Menú Principal";
            AnimarEntrada(IngresosSubMenu, desdeY: 16);
        }
        else if (subVista == "categorias")
        {
            BtnVolverAtras.ToolTip = "Volver a Dinero Ganado";
            AnimarEntrada(IngresosElegirCategoria, desdeY: 16);
        }
        else if (subVista == "registrar")
        {
            BtnVolverAtras.ToolTip = "Volver a elegir categoría";
            TxtCatIngresoElegida.Text = _categoriaIngresoSeleccionada;
            if (ChkIngFechaAuto.IsChecked == true)
            {
                TxtIngFecha.Text = DateTime.Today.ToString("yyyy-MM-dd");
                TxtIngFecha.IsEnabled = false;
            }
            AnimarEntrada(IngresosPanelRegistrar, desdeY: 18);
            TxtIngConcepto.Focus();
        }
        else if (subVista == "historial")
        {
            BtnVolverAtras.ToolTip = "Volver a Dinero Ganado";
            AnimarEntrada(IngresosPanelHistorial, desdeY: 16);
        }
    }

    private void MostrarSubVistaGastos(string subVista)
    {
        _vistaGastosActual = subVista;
        GastosSubMenu.Visibility = subVista == "submenu" ? Visibility.Visible : Visibility.Collapsed;
        GastosElegirCategoria.Visibility = subVista == "categorias" ? Visibility.Visible : Visibility.Collapsed;
        GastosPanelRegistrar.Visibility = subVista == "registrar" ? Visibility.Visible : Visibility.Collapsed;
        GastosPanelHistorial.Visibility = subVista == "historial" ? Visibility.Visible : Visibility.Collapsed;

        if (subVista == "submenu")
        {
            BtnVolverAtras.ToolTip = "Volver al Menú Principal";
            AnimarEntrada(GastosSubMenu, desdeY: 16);
        }
        else if (subVista == "categorias")
        {
            BtnVolverAtras.ToolTip = "Volver a Dinero Perdido / Gastos";
            AnimarEntrada(GastosElegirCategoria, desdeY: 16);
        }
        else if (subVista == "registrar")
        {
            BtnVolverAtras.ToolTip = "Volver a elegir categoría";
            TxtCatGastoElegida.Text = _categoriaGastoSeleccionada;
            if (ChkFechaAuto.IsChecked == true)
            {
                TxtGasFecha.Text = DateTime.Today.ToString("yyyy-MM-dd");
                TxtGasFecha.IsEnabled = false;
            }
            AnimarEntrada(GastosPanelRegistrar, desdeY: 18);
            TxtGasDesc.Focus();
        }
        else if (subVista == "historial")
        {
            BtnVolverAtras.ToolTip = "Volver a Dinero Perdido / Gastos";
            RefrescarTablaGastos();
            AnimarEntrada(GastosPanelHistorial, desdeY: 16);
        }
    }

    private void MostrarSubVistaCuentas(string subVista)
    {
        _vistaCuentasActual = subVista;
        CuentasSubMenu.Visibility = subVista == "submenu" ? Visibility.Visible : Visibility.Collapsed;
        CuentasElegirTipoAcreedor.Visibility = subVista == "tipo" ? Visibility.Visible : Visibility.Collapsed;
        CuentasPanelRegistrar.Visibility = subVista == "registrar" ? Visibility.Visible : Visibility.Collapsed;
        CuentasPanelHistorial.Visibility = subVista == "historial" ? Visibility.Visible : Visibility.Collapsed;

        if (subVista == "submenu")
        {
            BtnVolverAtras.ToolTip = "Volver al Menú Principal";
            AnimarEntrada(CuentasSubMenu, desdeY: 16);
        }
        else if (subVista == "tipo")
        {
            BtnVolverAtras.ToolTip = "Volver a Cuentas Pendientes";
            AnimarEntrada(CuentasElegirTipoAcreedor, desdeY: 16);
        }
        else if (subVista == "registrar")
        {
            BtnVolverAtras.ToolTip = "Volver a elegir Entidad o Persona";
            var esPersona = _tipoAcreedorSeleccionado == "Persona";
            TxtTipoAcreedorElegido.Text = _tipoAcreedorSeleccionado.ToUpperInvariant();
            LblCueAcreedor.Text = esPersona
                ? "Nombre de la Persona (ej. Juan Pérez, Hermano)"
                : "Nombre de la Entidad (ej. Banco BCP, Tarjeta CMR, Internet)";

            if (ChkCueFechaAuto.IsChecked == true)
            {
                TxtCueInicio.Text = DateTime.Today.ToString("yyyy-MM-dd");
                TxtCueInicio.IsEnabled = false;
            }
            AnimarEntrada(CuentasPanelRegistrar, desdeY: 18);
            TxtCueAcreedor.Focus();
        }
        else if (subVista == "historial")
        {
            BtnVolverAtras.ToolTip = "Volver a Cuentas Pendientes";
            AnimarEntrada(CuentasPanelHistorial, desdeY: 16);
        }
    }

    private void BtnVolverMenu_Click(object sender, RoutedEventArgs e)
    {
        if (_areaActual == "ingresos")
        {
            if (_vistaIngresosActual == "registrar")
            {
                MostrarSubVistaIngresos("categorias");
                return;
            }
            if (_vistaIngresosActual is "categorias" or "historial")
            {
                MostrarSubVistaIngresos("submenu");
                return;
            }
        }
        if (_areaActual == "gastos")
        {
            if (_vistaGastosActual == "registrar")
            {
                MostrarSubVistaGastos("categorias");
                return;
            }
            if (_vistaGastosActual is "categorias" or "historial")
            {
                MostrarSubVistaGastos("submenu");
                return;
            }
        }
        if (_areaActual == "cuentas")
        {
            if (_vistaCuentasActual == "registrar")
            {
                MostrarSubVistaCuentas("tipo");
                return;
            }
            if (_vistaCuentasActual is "tipo" or "historial")
            {
                MostrarSubVistaCuentas("submenu");
                return;
            }
        }
        MostrarMenuInicio();
    }

    private void TileResumen_Click(object sender, MouseButtonEventArgs e) => AbrirArea("resumen");
    private void TileIngresos_Click(object sender, MouseButtonEventArgs e) => AbrirArea("ingresos");
    private void TileGastos_Click(object sender, MouseButtonEventArgs e) => AbrirArea("gastos");
    private void TileCuentas_Click(object sender, MouseButtonEventArgs e) => AbrirArea("cuentas");

    private void TileIngresosRegistrar_Click(object sender, MouseButtonEventArgs e) => MostrarSubVistaIngresos("categorias");
    private void TileIngresosHistorial_Click(object sender, MouseButtonEventArgs e) => MostrarSubVistaIngresos("historial");
    private void BtnIrARegistrarIngreso_Click(object sender, RoutedEventArgs e) => MostrarSubVistaIngresos("categorias");

    private void TileGastosRegistrar_Click(object sender, MouseButtonEventArgs e) => MostrarSubVistaGastos("categorias");
    private void TileGastosHistorial_Click(object sender, MouseButtonEventArgs e) => MostrarSubVistaGastos("historial");
    private void BtnIrARegistrarGasto_Click(object sender, RoutedEventArgs e) => MostrarSubVistaGastos("categorias");

    private void TileCuentasRegistrar_Click(object sender, MouseButtonEventArgs e) => MostrarSubVistaCuentas("tipo");
    private void TileCuentasHistorial_Click(object sender, MouseButtonEventArgs e) => MostrarSubVistaCuentas("historial");
    private void BtnIrARegistrarCuenta_Click(object sender, RoutedEventArgs e) => MostrarSubVistaCuentas("tipo");

    // ------------------------------------------------------------------
    // CARGA DE IMÁGENES DE FONDO PROPIAS DEL USUARIO (CLIC DERECHO)
    // ------------------------------------------------------------------
    private void CargarTodasLasImagenesMenu()
    {
        CargarImagenCuadro("resumen", TileResumen, PillResumen, MenuResumenDato);
        CargarImagenCuadro("dinero_ganado", TileIngresos, PillIngresos, MenuIngresosDato);
        CargarImagenCuadro("dinero_perdido", TileGastos, PillGastos, MenuGastosDato);
        CargarImagenCuadro("cuentas_pendientes", TileCuentas, PillCuentas, MenuCuentasDato);
    }

    private void CargarImagenCuadro(string clave, Border tileBorder, Border pillBorder, TextBlock montoText)
    {
        string? encontrada = null;
        foreach (var ext in ExtensionesImagen)
        {
            var ruta = Path.Combine(_imagenesDir, clave + ext);
            if (File.Exists(ruta))
            {
                encontrada = ruta;
                break;
            }
        }

        if (encontrada == null)
        {
            tileBorder.Background = FinanceConstants.BrushFromHex("#141414");
            pillBorder.Background = Brushes.Transparent;
            montoText.Foreground = Brushes.White;
            return;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(encontrada, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            tileBorder.Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            pillBorder.Background = FinanceConstants.BrushFromHex("#BF000000");
            montoText.Foreground = Brushes.White;
        }
        catch
        {
            tileBorder.Background = FinanceConstants.BrushFromHex("#141414");
            pillBorder.Background = Brushes.Transparent;
            montoText.Foreground = Brushes.White;
        }
    }

    private void MenuElegirImagen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string clave) return;

        var dialog = new OpenFileDialog
        {
            Title = "Selecciona tu imagen de fondo para este cuadro",
            Filter = "Imágenes (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|Todos los archivos (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var ext = Path.GetExtension(dialog.FileName).ToLowerInvariant();
            if (!ExtensionesImagen.Contains(ext))
            {
                MessageBox.Show("Formato de imagen no soportado. Usa PNG, JPG, JPEG, BMP o WEBP.", "Formato",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            foreach (var oldExt in ExtensionesImagen)
            {
                var oldPath = Path.Combine(_imagenesDir, clave + oldExt);
                if (File.Exists(oldPath)) File.Delete(oldPath);
            }

            var destino = Path.Combine(_imagenesDir, clave + ext);
            File.Copy(dialog.FileName, destino, overwrite: true);
            CargarTodasLasImagenesMenu();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo cargar la imagen:\n{ex.Message}", "Error",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void MenuQuitarImagen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string clave) return;
        foreach (var ext in ExtensionesImagen)
        {
            var path = Path.Combine(_imagenesDir, clave + ext);
            if (File.Exists(path)) File.Delete(path);
        }
        CargarTodasLasImagenesMenu();
    }

    // ------------------------------------------------------------------
    // ACTUALIZACIÓN GENERAL DE DATOS
    // ------------------------------------------------------------------
    private void RefrescarTodo()
    {
        if (_isInitializing) return;

        var periodo = PeriodoSeleccionado;
        var r = _repo.ObtenerResumen(periodo);

        // Solo el monto en los 4 cuadros del Menú Inicial
        MenuResumenDato.Text = FinanceConstants.FmtSoles(r.BalanceNeto);
        MenuIngresosDato.Text = FinanceConstants.FmtSoles(r.TotalIngresos);
        MenuGastosDato.Text = FinanceConstants.FmtSoles(r.TotalGastos);
        MenuCuentasDato.Text = FinanceConstants.FmtSoles(r.TotalPendiente);

        // 1) KPIs del Dashboard
        KpiIngresos.Text = FinanceConstants.FmtSoles(r.TotalIngresos);
        KpiGastos.Text = FinanceConstants.FmtSoles(r.TotalGastos);
        KpiGastosSub.Text = $"{r.PorcentajeGastado:0.0}% de tus ingresos";

        KpiPendiente.Text = FinanceConstants.FmtSoles(r.TotalPendiente);
        KpiPendienteSub.Text = $"{r.CantidadCuentasActivas} activas ({r.CuentasVencidas} vencidas)";

        KpiInteres.Text = FinanceConstants.FmtSoles(r.InteresPagado);
        KpiInteresSub.Text = $"Histórico: {FinanceConstants.FmtSoles(r.InteresPagadoHistorico)}";

        KpiBalance.Text = FinanceConstants.FmtSoles(r.BalanceNeto);
        KpiBalanceSub.Text = r.MetaAhorro > 0m
            ? $"Meta {FinanceConstants.FmtSoles(r.MetaAhorro)} ({r.MetaAhorroPct:0}%)"
            : "Ingresos - gastos - pagos";

        // 2) Donut & Diagnóstico
        DonutChart.Items = r.Categorias;
        DonutChart.CenterTitle = "Total Perdido";
        DonutChart.CenterValue = FinanceConstants.FmtSoles(r.TotalGastos);
        ListaCategoriasDashboard.ItemsSource = r.Categorias;

        if (r.TotalGastos <= 0m)
        {
            TxtDiag1.Text = "Aún no registras gastos en este período.";
            TxtDiag2.Text = "Abre 'Dinero Perdido / Gastos' o usa 'Cargar Ejemplo'.";
        }
        else
        {
            TxtDiag1.Text = $"Tu mayor fuga está en '{r.MayorFugaCategoria}' ({FinanceConstants.FmtSoles(r.MayorFugaMonto)}).";
            TxtDiag2.Text = r.CategoriasExcedidas.Count > 0
                ? $"Alerta: excediste tu límite en {string.Join(", ", r.CategoriasExcedidas)}. Reduciendo 30% ahorrarías {FinanceConstants.FmtSoles(r.AhorroPotencial30)}."
                : $"Si reduces tus fugas en 30% ahorrarías {FinanceConstants.FmtSoles(r.AhorroPotencial30)} extra.";
        }

        // 3) Radar de Cuentas Pendientes y Barra Proporcional
        var totalStack = (double)(r.TotalCapitalPagadoHistorico + r.TotalPendiente + r.InteresPagadoHistorico);
        if (totalStack > 0)
        {
            var capVal = Math.Max(0.001, (double)r.TotalCapitalPagadoHistorico);
            var penVal = Math.Max(0.001, (double)r.TotalPendiente);
            var intVal = Math.Max(0.001, (double)r.InteresPagadoHistorico);
            ColBarCapital.Width = new GridLength(r.TotalCapitalPagadoHistorico > 0 ? capVal : 0, GridUnitType.Star);
            ColBarPendiente.Width = new GridLength(r.TotalPendiente > 0 ? penVal : 0, GridUnitType.Star);
            ColBarInteres.Width = new GridLength(r.InteresPagadoHistorico > 0 ? intVal : 0, GridUnitType.Star);

            var pctCap = (double)r.TotalCapitalPagadoHistorico / totalStack * 100.0;
            var pctPen = (double)r.TotalPendiente / totalStack * 100.0;
            var pctInt = (double)r.InteresPagadoHistorico / totalStack * 100.0;
            TxtProporcionDeuda.Text = $"Capital pagado {pctCap:0}%  •  Pendiente {pctPen:0}%  •  Interés {pctInt:0}%";
        }
        else
        {
            ColBarCapital.Width = new GridLength(0, GridUnitType.Star);
            ColBarPendiente.Width = new GridLength(1, GridUnitType.Star);
            ColBarInteres.Width = new GridLength(0, GridUnitType.Star);
            TxtProporcionDeuda.Text = "Sin deudas registradas";
        }

        ListaCuentasDashboard.ItemsSource = r.CuentasActivas;
        TxtSinCuentasDash.Visibility = r.CuentasActivas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // 4) Área Ingresos
        GridIngresos.ItemsSource = _repo.ListarIngresos(periodo);
        TxtSubMenuTotalIngresos.Text = FinanceConstants.FmtSoles(r.TotalIngresos);

        // 5) Área Gastos & mini tarjetas
        var catMap = r.Categorias.ToDictionary(c => c.Categoria, c => c.Total);
        MiniPasajes.Text = FinanceConstants.FmtSoles(catMap.GetValueOrDefault("Pasajes", 0m));
        MiniComida.Text = FinanceConstants.FmtSoles(catMap.GetValueOrDefault("Comida rápida", 0m));
        MiniBebidas.Text = FinanceConstants.FmtSoles(catMap.GetValueOrDefault("Bebidas", 0m));
        MiniGalletas.Text = FinanceConstants.FmtSoles(catMap.GetValueOrDefault("Galletas", 0m));
        MiniCompras.Text = FinanceConstants.FmtSoles(catMap.GetValueOrDefault("Compras", 0m));
        TxtSubMenuTotalGastos.Text = FinanceConstants.FmtSoles(r.TotalGastos);
        RefrescarTablaGastos();

        // 6) Área Cuentas Pendientes y Pagos
        GridCuentas.ItemsSource = r.Cuentas;
        GridPagos.ItemsSource = _repo.ListarPagos();
        TxtSubMenuTotalCuentas.Text = FinanceConstants.FmtSoles(r.TotalPendiente);
        TxtResumenCuentas.Text =
            $"Saldo pendiente: {FinanceConstants.FmtSoles(r.TotalPendiente)}   •   " +
            $"Interés pagado histórico: {FinanceConstants.FmtSoles(r.InteresPagadoHistorico)}   •   " +
            $"Cuentas activas: {r.CantidadCuentasActivas}   •   Vencidas: {r.CuentasVencidas}";
    }

    private void RefrescarTablaGastos()
    {
        if (_isInitializing) return;
        var filtroCat = CbFiltroGasCat.SelectedItem?.ToString() ?? "Todas";
        GridGastos.ItemsSource = _repo.ListarGastos(PeriodoSeleccionado, filtroCat);
    }

    // ------------------------------------------------------------------
    // SINCRONIZACIÓN OFFLINE-FIRST CON CPANEL
    // ------------------------------------------------------------------
    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _syncTimer.Stop();
        _pillHideTimer.Stop();
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _sync.SyncStatusChanged -= OnSyncStatusChanged;
        _sync.Dispose();
        _updater.Dispose();
    }

    private async Task BuscarActualizacionSilenciosaAsync()
    {
        try
        {
            await Task.Delay(3000);
            if (!CloudSyncService.HayRedDisponible()) return;

            var repo = AppUpdateService.ResolveGitHubRepo(_sync.Config);
            if (string.IsNullOrWhiteSpace(repo)) return;

            var res = await _updater.CheckForUpdatesAsync(repo);
            if (res.HasUpdate && res.Update != null)
            {
                _actualizacionPendiente = res.Update;
                await Dispatcher.InvokeAsync(() =>
                {
                    TxtUpdatePill.Text = $"⬆ Actualizar a v{res.Update.LatestVersion}";
                    UpdatePillBorder.Visibility = Visibility.Visible;
                });
            }
        }
        catch
        {
            // Chequeo silencioso: nunca interrumpir al usuario si falla la red
        }
    }

    private void UpdatePill_Click(object sender, MouseButtonEventArgs e)
    {
        if (_actualizacionPendiente == null) return;
        var dlg = new UpdateDialog(_updater, _actualizacionPendiente) { Owner = this };
        dlg.ShowDialog();
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        if (!_sync.EstaConectado || _sync.IsSyncing || _authExpirada || !CloudSyncService.HayRedDisponible())
            return;

        // Evitar llamadas excesivas al alternar ventanas (mínimo 15 s entre auto-refrescos si no hay pendientes)
        if (_sync.Pendientes > 0 || (DateTime.UtcNow - _ultimaAutoSync).TotalSeconds >= 15)
        {
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            ActualizarPastillaSync(null);
            if (e.IsAvailable && _sync.EstaConectado && !_authExpirada)
            {
                _ = SincronizarEnSegundoPlanoAsync();
            }
        });
    }

    private void OnSyncStatusChanged(SyncResult? result)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (result != null)
            {
                _authExpirada = result.AuthExpired;
                if (result.Success)
                {
                    _ultimaAutoSync = DateTime.UtcNow;
                    RefrescarTodo();
                }
            }
            ActualizarPastillaSync(result);
        });
    }

    private async Task SincronizarEnSegundoPlanoAsync()
    {
        if (!_sync.EstaConectado || _sync.IsSyncing) return;
        _ultimaAutoSync = DateTime.UtcNow;
        await _sync.SincronizarAsync();
    }

    private void ActualizarPastillaSync(SyncResult? ultimoResultado)
    {
        if (SyncPillBorder == null || TxtSyncPill == null) return;
        _pillHideTimer.Stop();

        Title = _sync.EstaConectado && !string.IsNullOrWhiteSpace(_sync.Config.Usuario)
            ? $"Control Financiero — {_sync.Config.Usuario} (S/)"
            : "Control Financiero Personal — .NET (S/)";

        if (!_sync.EstaConectado)
        {
            SyncPillBorder.Background = FinanceConstants.BrushFromHex("#E61A1A1A");
            SyncPillBorder.BorderBrush = FinanceConstants.BrushFromHex("#404040");
            TxtSyncPill.Foreground = FinanceConstants.BrushFromHex("#E5E5E5");
            TxtSyncPill.Text = "☁ Iniciar sesión (cPanel)";
            SyncPillBorder.Visibility = Visibility.Visible;
            return;
        }

        var pend = _sync.Pendientes;

        if (_sync.IsSyncing)
        {
            SyncPillBorder.Background = FinanceConstants.BrushFromHex("#F2111111");
            SyncPillBorder.BorderBrush = FinanceConstants.BrushFromHex("#F59E0B");
            TxtSyncPill.Foreground = FinanceConstants.BrushFromHex("#FDE68A");
            TxtSyncPill.Text = pend > 0 ? $"↻ Sincronizando ({pend})..." : "↻ Sincronizando...";
            SyncPillBorder.Visibility = Visibility.Visible;
            return;
        }

        if (_authExpirada || ultimoResultado?.AuthExpired == true)
        {
            SyncPillBorder.Background = FinanceConstants.BrushFromHex("#F27F1D1D");
            SyncPillBorder.BorderBrush = FinanceConstants.BrushFromHex("#EF4444");
            TxtSyncPill.Foreground = Brushes.White;
            TxtSyncPill.Text = "⚠ Sesión vencida • Clic para reconectar";
            SyncPillBorder.Visibility = Visibility.Visible;
            return;
        }

        if (!CloudSyncService.HayRedDisponible() || ultimoResultado?.IsOffline == true)
        {
            SyncPillBorder.Background = FinanceConstants.BrushFromHex("#F21A1A1A");
            SyncPillBorder.BorderBrush = FinanceConstants.BrushFromHex("#737373");
            TxtSyncPill.Foreground = FinanceConstants.BrushFromHex("#F5F5F5");
            TxtSyncPill.Text = pend > 0
                ? $"Sin internet • {pend} pendiente{(pend == 1 ? "" : "s")}"
                : "Modo sin internet";
            SyncPillBorder.Visibility = Visibility.Visible;
            return;
        }

        if (pend > 0)
        {
            SyncPillBorder.Background = FinanceConstants.BrushFromHex("#F21A1A1A");
            SyncPillBorder.BorderBrush = FinanceConstants.BrushFromHex("#F59E0B");
            TxtSyncPill.Foreground = FinanceConstants.BrushFromHex("#FDE68A");
            TxtSyncPill.Text = $"↻ {pend} pendiente{(pend == 1 ? "" : "s")} por subir";
            SyncPillBorder.Visibility = Visibility.Visible;
            return;
        }

        if (ultimoResultado?.Success == true)
        {
            SyncPillBorder.Background = FinanceConstants.BrushFromHex("#F216A34A");
            SyncPillBorder.BorderBrush = FinanceConstants.BrushFromHex("#4ADE80");
            TxtSyncPill.Foreground = Brushes.White;
            TxtSyncPill.Text = ultimoResultado.UploadedCount > 0
                ? $"✓ Sincronizado ({ultimoResultado.UploadedCount} subido{(ultimoResultado.UploadedCount == 1 ? "" : "s")})"
                : "✓ Sincronizado con cPanel";
            SyncPillBorder.Visibility = Visibility.Visible;
            _pillHideTimer.Start();
            return;
        }

        SyncPillBorder.Visibility = Visibility.Collapsed;
    }

    private void AbrirConfigNube()
    {
        var dlg = new SyncConfigDialog(_repo, _sync, _updater) { Owner = this };
        dlg.ShowDialog();
        _authExpirada = false;
        RefrescarTodo();
        ActualizarPastillaSync(dlg.HuboSincronizacion ? new SyncResult { Success = true } : null);
    }

    private void BtnSyncCloud_Click(object sender, RoutedEventArgs e) => AbrirConfigNube();

    private void SyncPill_Click(object sender, MouseButtonEventArgs e)
    {
        if (!_sync.EstaConectado || _authExpirada)
        {
            AbrirConfigNube();
            return;
        }

        if (CloudSyncService.HayRedDisponible() && !_sync.IsSyncing)
        {
            _ = SincronizarEnSegundoPlanoAsync();
        }
        else
        {
            AbrirConfigNube();
        }
    }

    // ------------------------------------------------------------------
    // EVENTOS BARRA SUPERIOR
    // ------------------------------------------------------------------
    private void CbPeriodo_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefrescarTodo();

    private void BtnPresupuestos_Click(object sender, RoutedEventArgs e)
    {
        var actuales = _repo.ObtenerPresupuestos();
        var dlg = new PresupuestosDialog(actuales) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _repo.GuardarPresupuestos(dlg.Resultados);
            _sync.EncolarPresupuestos(dlg.Resultados);
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    private void BtnExportarCsv_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Selecciona la carpeta para exportar los archivos CSV (Excel)",
            InitialDirectory = AppDomain.CurrentDomain.BaseDirectory
        };
        if (dialog.ShowDialog() == true)
        {
            var archivos = _repo.ExportarCsv(dialog.FolderName);
            var nombres = string.Join("\n", archivos.Select(Path.GetFileName));
            MessageBox.Show($"Archivos CSV exportados en:\n{dialog.FolderName}\n\n{nombres}",
                "Exportación completada", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnCargarEjemplo_Click(object sender, RoutedEventArgs e)
    {
        var resp = MessageBox.Show(
            "¿Deseas agregar registros de ejemplo en Soles (ingresos, pasajes, comida rápida, bebidas, galletas, compras, cuentas con intereses y límites) para probar el sistema?",
            "Cargar datos de ejemplo",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (resp == MessageBoxResult.Yes)
        {
            _repo.CargarDatosEjemplo();
            _sync.EncolarCargarEjemplo();
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    // ------------------------------------------------------------------
    // EVENTOS INGRESOS
    // ------------------------------------------------------------------
    private void BtnElegirCatIngreso_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Content is string cat)
        {
            _categoriaIngresoSeleccionada = cat;
            TxtIngConcepto.Clear();
            TxtIngMonto.Clear();
            TxtIngNotas.Clear();
            MostrarSubVistaIngresos("registrar");
        }
    }

    private void ChkIngFechaAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (TxtIngFecha == null) return;
        if (ChkIngFechaAuto.IsChecked == true)
        {
            TxtIngFecha.Text = DateTime.Today.ToString("yyyy-MM-dd");
            TxtIngFecha.IsEnabled = false;
        }
        else
        {
            TxtIngFecha.IsEnabled = true;
            TxtIngFecha.Focus();
            TxtIngFecha.SelectAll();
        }
    }

    private void BtnAgregarIngreso_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var fecha = ChkIngFechaAuto.IsChecked == true
                ? DateTime.Today.ToString("yyyy-MM-dd")
                : ValidarFecha(TxtIngFecha.Text);
            var cat = _categoriaIngresoSeleccionada;
            var concepto = string.IsNullOrWhiteSpace(TxtIngConcepto.Text) ? $"Ingreso de {cat}" : TxtIngConcepto.Text.Trim();
            var monto = ParseDecimalPositivo(TxtIngMonto.Text, "Monto ganado");

            var nuevoIngreso = new Ingreso
            {
                Fecha = fecha,
                Concepto = concepto,
                Categoria = cat,
                Monto = monto,
                Notas = TxtIngNotas.Text.Trim()
            };
            var localId = _repo.AgregarIngreso(nuevoIngreso);
            _sync.EncolarAgregarIngreso(localId, nuevoIngreso);

            TxtIngConcepto.Clear();
            TxtIngMonto.Clear();
            TxtIngNotas.Clear();
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();

            // Mostrar alerta pantalla completa verde animada con check
            MostrarAlertaGuardadoAnimada(
                tipo: "ingreso",
                textoBtnOtro: "+ Registrar otro ingreso",
                detalle: $"{cat}  •  {concepto}  •  {FinanceConstants.FmtSoles(monto)}",
                subtitulo: $"Se guardó {FinanceConstants.FmtSoles(monto)} en '{cat}'.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Error al registrar ingreso", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnEditarIngreso_Click(object sender, RoutedEventArgs e) => EditarIngresoSeleccionado();
    private void GridIngresos_MouseDoubleClick(object sender, MouseButtonEventArgs e) => EditarIngresoSeleccionado();

    private void EditarIngresoSeleccionado()
    {
        if (GridIngresos.SelectedItem is not Ingreso ingreso)
        {
            MessageBox.Show("Selecciona un ingreso de la tabla para editar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new EditarRegistroDialog(ingreso) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.IngresoEditado != null)
        {
            _repo.ActualizarIngreso(dlg.IngresoEditado);
            _sync.EncolarActualizarIngreso(dlg.IngresoEditado);
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    private void BtnEliminarIngreso_Click(object sender, RoutedEventArgs e)
    {
        if (GridIngresos.SelectedItem is not Ingreso ingreso)
        {
            MessageBox.Show("Selecciona un ingreso para eliminar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show($"¿Eliminar el ingreso '{ingreso.Concepto}' ({ingreso.MontoTexto})?", "Confirmar",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _repo.EliminarIngreso(ingreso.Id);
            _sync.EncolarEliminarIngreso(ingreso.Id);
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    // ------------------------------------------------------------------
    // EVENTOS GASTOS / DINERO PERDIDO
    // ------------------------------------------------------------------
    private void BtnElegirCatGasto_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Content is string cat)
        {
            _categoriaGastoSeleccionada = cat;
            TxtGasDesc.Clear();
            TxtGasMonto.Clear();
            MostrarSubVistaGastos("registrar");
        }
    }

    private void ChkFechaAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (TxtGasFecha == null) return;
        if (ChkFechaAuto.IsChecked == true)
        {
            TxtGasFecha.Text = DateTime.Today.ToString("yyyy-MM-dd");
            TxtGasFecha.IsEnabled = false;
        }
        else
        {
            TxtGasFecha.IsEnabled = true;
            TxtGasFecha.Focus();
            TxtGasFecha.SelectAll();
        }
    }

    private void CbFiltroGasCat_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefrescarTablaGastos();

    private void BtnAgregarGasto_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var fecha = ChkFechaAuto.IsChecked == true
                ? DateTime.Today.ToString("yyyy-MM-dd")
                : ValidarFecha(TxtGasFecha.Text);
            var cat = _categoriaGastoSeleccionada;
            var desc = string.IsNullOrWhiteSpace(TxtGasDesc.Text) ? $"Gasto en {cat}" : TxtGasDesc.Text.Trim();
            var monto = ParseDecimalPositivo(TxtGasMonto.Text, "Monto gastado");

            var nuevoGasto = new Gasto
            {
                Fecha = fecha,
                Categoria = cat,
                Descripcion = desc,
                Monto = monto,
                EsFuga = ChkGasEsFuga.IsChecked == true
            };
            var localId = _repo.AgregarGasto(nuevoGasto);
            _sync.EncolarAgregarGasto(localId, nuevoGasto);

            TxtGasDesc.Clear();
            TxtGasMonto.Clear();
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();

            // Mostrar alerta pantalla completa verde animada con check
            MostrarAlertaGuardadoAnimada(
                tipo: "gasto",
                textoBtnOtro: "+ Registrar otro gasto",
                detalle: $"{cat}  •  {desc}  •  {FinanceConstants.FmtSoles(monto)}",
                subtitulo: $"Se guardó {FinanceConstants.FmtSoles(monto)} en '{cat}'.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Error al registrar gasto", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AvanzarDesdeAlertaGuardado()
    {
        if (OverlayGastoGuardado.Visibility != Visibility.Visible) return;
        if ((DateTime.UtcNow - _overlayGuardadoMostradoEn).TotalMilliseconds < 180) return;

        TxtOverlayHint.BeginAnimation(OpacityProperty, null);
        OverlayGastoGuardado.Visibility = Visibility.Collapsed;
        AnimarCardSiguientePaso();
    }

    private void OverlayGastoGuardado_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        AvanzarDesdeAlertaGuardado();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (OverlayGastoGuardado.Visibility == Visibility.Visible)
        {
            e.Handled = true;
            AvanzarDesdeAlertaGuardado();
            return;
        }

        if (e.Key == Key.Escape &&
            OverlaySiguientePasoGasto.Visibility != Visibility.Visible &&
            _areaActual != "menu")
        {
            e.Handled = true;
            BtnVolverMenu_Click(sender, new RoutedEventArgs());
        }
    }

    private void BtnSiguienteRegistrarOtro_Click(object sender, RoutedEventArgs e)
    {
        OverlaySiguientePasoGasto.Visibility = Visibility.Collapsed;
        if (_ultimoTipoGuardado == "ingreso")
            MostrarSubVistaIngresos("categorias");
        else if (_ultimoTipoGuardado == "cuenta")
            MostrarSubVistaCuentas("tipo");
        else
            MostrarSubVistaGastos("categorias");
    }

    private void BtnSiguienteVerHistorial_Click(object sender, RoutedEventArgs e)
    {
        OverlaySiguientePasoGasto.Visibility = Visibility.Collapsed;
        if (_ultimoTipoGuardado == "ingreso")
            MostrarSubVistaIngresos("historial");
        else if (_ultimoTipoGuardado == "cuenta")
            MostrarSubVistaCuentas("historial");
        else
            MostrarSubVistaGastos("historial");
    }

    private void BtnEditarGasto_Click(object sender, RoutedEventArgs e) => EditarGastoSeleccionado();
    private void GridGastos_MouseDoubleClick(object sender, MouseButtonEventArgs e) => EditarGastoSeleccionado();

    private void EditarGastoSeleccionado()
    {
        if (GridGastos.SelectedItem is not Gasto gasto)
        {
            MessageBox.Show("Selecciona un gasto de la tabla para editar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new EditarRegistroDialog(gasto) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.GastoEditado != null)
        {
            _repo.ActualizarGasto(dlg.GastoEditado);
            _sync.EncolarActualizarGasto(dlg.GastoEditado);
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    private void BtnEliminarGasto_Click(object sender, RoutedEventArgs e)
    {
        if (GridGastos.SelectedItem is not Gasto gasto)
        {
            MessageBox.Show("Selecciona un gasto para eliminar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show($"¿Eliminar el gasto '{gasto.Descripcion}' ({gasto.MontoTexto})?", "Confirmar",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _repo.EliminarGasto(gasto.Id);
            _sync.EncolarEliminarGasto(gasto.Id);
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    // ------------------------------------------------------------------
    // EVENTOS CUENTAS PENDIENTES, TIEMPO DE PAGO E INTERESES
    // ------------------------------------------------------------------
    private void BtnElegirTipoAcreedor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tipo)
        {
            _tipoAcreedorSeleccionado = tipo;
            TxtCueAcreedor.Clear();
            TxtCueDesc.Clear();
            TxtCueMonto.Clear();
            TxtCueTasa.Text = "0";
            TxtCueCuotas.Text = "1";
            TxtCueIntIni.Text = "0";
            MostrarSubVistaCuentas("registrar");
        }
    }

    private void ChkCueFechaAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (TxtCueInicio == null) return;
        if (ChkCueFechaAuto.IsChecked == true)
        {
            TxtCueInicio.Text = DateTime.Today.ToString("yyyy-MM-dd");
            TxtCueInicio.IsEnabled = false;
        }
        else
        {
            TxtCueInicio.IsEnabled = true;
            TxtCueInicio.Focus();
            TxtCueInicio.SelectAll();
        }
    }

    private void BtnPlazoRapido_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out var dias))
        {
            TxtCueVenc.Text = DateTime.Today.AddDays(dias).ToString("yyyy-MM-dd");
        }
    }

    private void CueCalc_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (TxtCueEstimado == null) return;
        decimal.TryParse(TxtCueMonto.Text.Trim().Replace(",", "."), NumberStyles.Number, CultureInfo.InvariantCulture, out var monto);
        decimal.TryParse(TxtCueTasa.Text.Trim().Replace(",", "."), NumberStyles.Number, CultureInfo.InvariantCulture, out var tasa);
        int.TryParse(TxtCueCuotas.Text.Trim(), out var cuotas);
        if (cuotas < 1) cuotas = 1;

        var interesMensual = Math.Round(monto * (tasa / 100m), 2);
        var cuotaAprox = monto > 0 ? Math.Round((monto / cuotas) + interesMensual, 2) : 0m;
        TxtCueEstimado.Text = $"Cuota aprox.: {FinanceConstants.FmtSoles(cuotaAprox)}  •  Interés/mes aprox.: {FinanceConstants.FmtSoles(interesMensual)}";
    }

    private void BtnAgregarCuenta_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var acreedor = TxtCueAcreedor.Text.Trim();
            if (string.IsNullOrWhiteSpace(acreedor))
                throw new ArgumentException($"Escribe el nombre de la {_tipoAcreedorSeleccionado.ToLowerInvariant()}.");

            var monto = ParseDecimalPositivo(TxtCueMonto.Text, "Monto Capital");
            var tasa = ParseDecimalNoNegativo(TxtCueTasa.Text, "Tasa de Interés");
            var fInicio = ChkCueFechaAuto.IsChecked == true
                ? DateTime.Today.ToString("yyyy-MM-dd")
                : ValidarFecha(TxtCueInicio.Text);
            var fVenc = ValidarFecha(TxtCueVenc.Text);
            if (!int.TryParse(TxtCueCuotas.Text.Trim(), out var cuotas) || cuotas < 1)
                throw new ArgumentException("N° de cuotas debe ser 1 o mayor.");
            var intIni = ParseDecimalNoNegativo(TxtCueIntIni.Text, "Interés inicial");

            var nuevaCuenta = new CuentaPendiente
            {
                TipoAcreedor = _tipoAcreedorSeleccionado,
                Acreedor = acreedor,
                Descripcion = TxtCueDesc.Text.Trim(),
                MontoOriginal = monto,
                TasaInteres = tasa,
                FechaInicio = fInicio,
                FechaVencimiento = fVenc,
                PlazoCuotas = cuotas
            };
            var localId = _repo.AgregarCuenta(nuevaCuenta, intIni);
            _sync.EncolarAgregarCuenta(localId, nuevaCuenta, intIni);

            TxtCueAcreedor.Clear();
            TxtCueDesc.Clear();
            TxtCueMonto.Clear();
            TxtCueIntIni.Text = "0";
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();

            // Mostrar alerta pantalla completa verde animada con check
            MostrarAlertaGuardadoAnimada(
                tipo: "cuenta",
                textoBtnOtro: "+ Registrar otra cuenta",
                detalle: $"{_tipoAcreedorSeleccionado}  •  {acreedor}  •  {FinanceConstants.FmtSoles(monto)}",
                subtitulo: $"Cuenta con '{acreedor}' ({FinanceConstants.FmtSoles(monto)}) guardada.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Error al registrar cuenta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnRegistrarPago_Click(object sender, RoutedEventArgs e)
    {
        if (GridCuentas.SelectedItem is not CuentaPendiente cuenta)
        {
            MessageBox.Show("Primero selecciona una cuenta de la tabla para registrar su pago.", "Seleccionar cuenta",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dlg = new PagoCuentaDialog(cuenta) { Owner = this };
        if (dlg.ShowDialog() == true)
        {
            _repo.RegistrarPagoCuenta(
                cuenta.Id,
                dlg.FechaPago,
                dlg.MontoCapital,
                dlg.MontoInteres,
                dlg.SumarCuota,
                dlg.Notas,
                dlg.NuevaFechaVencimiento);
            _sync.EncolarPagoCuenta(
                cuenta.Id,
                dlg.FechaPago,
                dlg.MontoCapital,
                dlg.MontoInteres,
                dlg.SumarCuota,
                dlg.Notas,
                dlg.NuevaFechaVencimiento);
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    private void BtnEditarCuenta_Click(object sender, RoutedEventArgs e) => EditarCuentaSeleccionada();
    private void GridCuentas_MouseDoubleClick(object sender, MouseButtonEventArgs e) => EditarCuentaSeleccionada();

    private void EditarCuentaSeleccionada()
    {
        if (GridCuentas.SelectedItem is not CuentaPendiente cuenta)
        {
            MessageBox.Show("Selecciona una cuenta para editar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var dlg = new EditarRegistroDialog(cuenta) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.CuentaEditada != null)
        {
            _repo.ActualizarCuenta(dlg.CuentaEditada);
            _sync.EncolarActualizarCuenta(dlg.CuentaEditada);
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    private void BtnEliminarCuenta_Click(object sender, RoutedEventArgs e)
    {
        if (GridCuentas.SelectedItem is not CuentaPendiente cuenta)
        {
            MessageBox.Show("Selecciona una cuenta para eliminar.", "Aviso", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show($"¿Eliminar la cuenta '{cuenta.Acreedor}' y todo su historial de pagos?", "Confirmar",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            _repo.EliminarCuenta(cuenta.Id);
            _sync.EncolarEliminarCuenta(cuenta.Id);
            RefrescarTodo();
            _ = SincronizarEnSegundoPlanoAsync();
        }
    }

    // ------------------------------------------------------------------
    // UTILIDADES DE VALIDACIÓN
    // ------------------------------------------------------------------
    private static string ValidarFecha(string raw)
    {
        var txt = raw.Trim();
        if (string.IsNullOrEmpty(txt)) return DateTime.Today.ToString("yyyy-MM-dd");
        if (!DateTime.TryParseExact(txt, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException($"Fecha inválida '{txt}'. Usa formato AAAA-MM-DD.");
        return txt;
    }

    private static decimal ParseDecimalPositivo(string raw, string campo)
    {
        var clean = raw.Trim().Replace(",", ".");
        if (!decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out var val) || val <= 0m)
            throw new ArgumentException($"'{campo}' debe ser un número mayor a 0.");
        return Math.Round(val, 2);
    }

    private static decimal ParseDecimalNoNegativo(string raw, string campo)
    {
        var clean = raw.Trim().Replace(",", ".");
        if (string.IsNullOrEmpty(clean)) return 0m;
        if (!decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out var val) || val < 0m)
            throw new ArgumentException($"'{campo}' debe ser 0 o mayor.");
        return Math.Round(val, 2);
    }
}
