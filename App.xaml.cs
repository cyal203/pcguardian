using System.Windows;
using System.Windows.Threading;
using PcGuardian.Core;

namespace PcGuardian;

public partial class App : Application
{
    private Mutex? _singleInstance;
    private EventWaitHandle? _showRequest;
    private CancellationTokenSource? _showRequests;

    /// <summary>Ícone compartilhado entre a bandeja e as janelas.</summary>
    public static System.Windows.Media.ImageSource? AppIcon { get; set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex) WriteError(ex);
        };

        if (e.Args.Any(a => a.Equals("--selftest", StringComparison.OrdinalIgnoreCase) ||
                            a.Equals("--scan-cleanup", StringComparison.OrdinalIgnoreCase)))
        {
            SelfTest.Run(e.Args);
            Shutdown(Environment.ExitCode);
            return;
        }

        // Atalho de diagnóstico: abre direto a tela de configurações.
        if (e.Args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase)))
        {
            AppIcon = Ui.AppIcons.LoadWindowIcon();
            new SettingsWindow(ConfigStore.Load()).Show();
            return;
        }

        AppIcon = Ui.AppIcons.LoadWindowIcon();

        _singleInstance = new Mutex(true, @"Local\PcGuardian.SingleInstance", out var isFirstInstance);
        if (!isFirstInstance)
        {
            // Já existe uma instância (talvez minimizada na bandeja): pede para ela abrir o painel.
            if (!NativeMethods.RequestShowExisting())
                MessageBox.Show("O Guardião de Recursos já está em execução.\n" +
                                "Procure o ícone na bandeja do sistema.",
                    "Guardião de Recursos", MessageBoxButton.OK, MessageBoxImage.Information);

            Shutdown(0);
            return;
        }

        var config = ConfigStore.Load();
        if (config.StartWithWindows) ConfigStore.ApplyStartup(true);

        var engine = new MonitorEngine(config);
        var window = new MainWindow(config, engine);
        MainWindow = window;

        var cleanup = e.Args.Any(a => a.Equals("--cleanup", StringComparison.OrdinalIgnoreCase));
        var startup = e.Args.Any(a => a.Equals("--startup", StringComparison.OrdinalIgnoreCase));
        var largeFiles = e.Args.Any(a => a.Equals("--largefiles", StringComparison.OrdinalIgnoreCase));
        var dns = e.Args.Any(a => a.Equals("--dns", StringComparison.OrdinalIgnoreCase));
        var notes = e.Args.Any(a => a.Equals("--notes", StringComparison.OrdinalIgnoreCase));
        var updated = e.Args.Any(a => a.Equals("--updated", StringComparison.OrdinalIgnoreCase));
        var restored = e.Args.Any(a => a.Equals("--restored", StringComparison.OrdinalIgnoreCase));
        var versions = e.Args.Any(a => a.Equals("--versions", StringComparison.OrdinalIgnoreCase));
        var diagnose = e.Args.Any(a => a.Equals("--diagnose", StringComparison.OrdinalIgnoreCase));
        var bloatware = e.Args.Any(a => a.Equals("--bloatware", StringComparison.OrdinalIgnoreCase));
        var forceShow = e.Args.Any(a => a.Equals("--show", StringComparison.OrdinalIgnoreCase)) ||
                        cleanup || startup || largeFiles || dns || notes || versions || diagnose || bloatware;
        var startHidden = !forceShow &&
                          (e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase))
                           || config.StartMinimized);

        if (startHidden && config.MinimizeToTray)
            window.StartHidden();
        else
            window.Show();

        StartShowRequestListener(window);

        if (config.Widget.Enabled)
            window.ShowWidget(persist: false);

        window.StartUpdates();

        if (updated)
            Dispatcher.BeginInvoke(window.ShowUpdatedNotice);

        if (cleanup)
            Dispatcher.BeginInvoke(window.OpenDeepClean);

        if (startup)
            Dispatcher.BeginInvoke(window.OpenStartup);

        if (largeFiles)
            Dispatcher.BeginInvoke(window.OpenLargeFiles);

        if (dns)
            Dispatcher.BeginInvoke(window.FlushDns);

        if (notes)
            Dispatcher.BeginInvoke(() => window.OpenNotes());

        if (versions)
            Dispatcher.BeginInvoke(window.OpenVersions);

        if (diagnose)
            Dispatcher.BeginInvoke(window.OpenDiagnostics);

        if (bloatware)
            Dispatcher.BeginInvoke(window.OpenBloatware);

        if (restored)
            Dispatcher.BeginInvoke(window.ShowRestoredNotice);

        // Guarda a versão anterior como backup e remove as sobras da atualização.
        Task.Run(async () =>
        {
            await Task.Delay(5000);
            BackupStore.ImportOldFiles();
            Updater.CleanupOldFiles();
        });
    }

    /// <summary>
    /// Libera a instância única antes de abrir o novo executável durante a
    /// atualização automática (o processo antigo ainda está encerrando).
    /// </summary>
    public static void ReleaseSingleInstanceForUpdate()
    {
        if (Application.Current is not App app) return;

        try { app._singleInstance?.ReleaseMutex(); } catch { }
        try { app._singleInstance?.Dispose(); } catch { }
        app._singleInstance = null;
    }

    /// <summary>
    /// Ouve o pedido de "abrir painel" de uma segunda instância, mesmo quando a principal
    /// está oculta na bandeja desde o login.
    /// </summary>
    private void StartShowRequestListener(MainWindow window)
    {
        try
        {
            _showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, NativeMethods.ShowRequestEventName);
        }
        catch
        {
            return;
        }

        _showRequests = new CancellationTokenSource();
        var token = _showRequests.Token;
        var handle = _showRequest;

        Task.Run(() =>
        {
            while (!token.IsCancellationRequested)
            {
                if (!handle.WaitOne(500)) continue;
                if (token.IsCancellationRequested) break;

                Dispatcher.BeginInvoke(() =>
                {
                    if (!Dispatcher.HasShutdownStarted) window.ShowFromTray();
                });
            }
        }, token);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        WriteError(e.Exception);
        e.Handled = true;
    }

    private static void WriteError(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.Folder);
            File.AppendAllText(ConfigStore.LogPath,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [erro] {ex}{Environment.NewLine}");
        }
        catch
        {
            // último recurso: nada a fazer
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _showRequests?.Cancel();
            _showRequest?.Set();
        }
        catch
        {
            // encerrando
        }

        try { _singleInstance?.ReleaseMutex(); } catch { }
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
