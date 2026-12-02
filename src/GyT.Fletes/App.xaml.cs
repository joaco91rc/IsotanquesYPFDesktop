using System.Windows;
using GyT.Fletes.Data;
using GyT.Fletes.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;

namespace GyT.Fletes;

public partial class App : Application
{
    private ServiceProvider? _services;
    private static Mutex? _instancia;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instancia = new Mutex(true, "GyTFletes_InstanciaUnica", out var esPrimera);
        if (!esPrimera)
        {
            MessageBox.Show("Liquidación de Fletes ya está abierta en esta PC.", "Liquidación de Fletes",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Error inesperado", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        try
        {
            var settings = AppSettings.Load();
            DbInitializer.EnsureDatabase();
            DbInitializer.TalonarioDesdeConfiguracion(settings.CartaPorte);
            DbInitializer.DestinoDesdeConfiguracion(settings.CartaPorte);

            var sc = new ServiceCollection();
            sc.AddWpfBlazorWebView();
#if DEBUG
            sc.AddBlazorWebViewDeveloperTools();
#endif
            sc.AddMudServices(cfg =>
            {
                cfg.SnackbarConfiguration.PositionClass = MudBlazor.Defaults.Classes.Position.BottomRight;
                cfg.SnackbarConfiguration.VisibleStateDuration = 4000;
            });

            sc.AddSingleton(settings);
            sc.AddDbContextFactory<FletesDbContext>(o => o.UseSqlite($"Data Source={AppPaths.DatabaseFile};Foreign Keys=True"));

            sc.AddSingleton<AuthService>();
            sc.AddSingleton<BackupService>();
            sc.AddSingleton<IFileDialogService, WpfFileDialogService>();
            sc.AddSingleton<AppEvents>();
            sc.AddTransient<CalculoViajeService>();
            sc.AddTransient<ViajesService>();
            sc.AddTransient<ImportadorViajesService>();
            sc.AddTransient<ImportadorTarifasService>();
            sc.AddTransient<TarifaService>();
            sc.AddTransient<LiquidacionService>();
            sc.AddTransient<ExportYpfService>();
            sc.AddTransient<PlantillaService>();
            sc.AddTransient<MaestrosService>();
            sc.AddTransient<AbmOpcionesService>();
            sc.AddTransient<AdjuntosService>();
            sc.AddSingleton<AbmExcelService>();
            sc.AddTransient<IsotanquesService>();
            sc.AddSingleton<TalonariosService>();
            sc.AddTransient<CartaPorteService>();
            sc.AddTransient<CargasPuertoService>();
            sc.AddTransient<ReclamosEstadiaService>();
            sc.AddSingleton<ColaImpresionCartas>();

            _services = sc.BuildServiceProvider();
            Resources.Add("services", _services);
            // Los avisos del talonario se muestran mientras se escribe el número: se cargan una vez al arrancar.
            var talonarios = _services.GetRequiredService<TalonariosService>();
            Task.Run(() => talonarios.ResumenAsync()).GetAwaiter().GetResult();   // fuera del hilo de la ventana: sin riesgo de bloqueo

            new MainWindow().Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"No se pudo iniciar la aplicación.\n\n{ex.Message}", "Liquidación de Fletes",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _services?.GetService<BackupService>()?.Ejecutar("cierre"); } catch { /* el backup nunca impide cerrar */ }
        _services?.Dispose();
        _instancia?.Dispose();
        base.OnExit(e);
    }
}
