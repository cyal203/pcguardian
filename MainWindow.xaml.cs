using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PcGuardian.Controls;
using PcGuardian.Core;
using PcGuardian.Ui;

namespace PcGuardian;

public partial class MainWindow : Window
{
    private const int HistorySize = 90;

    private readonly AppConfig _config;
    private readonly MonitorEngine _engine;

    private readonly ObservableCollection<ProcRow> _rows = new();
    private readonly Dictionary<int, ProcRow> _rowMap = new();
    private readonly ObservableCollection<LogItem> _log = new();

    private readonly List<double> _cpuHistory = new();
    private readonly List<double> _ramHistory = new();
    private readonly List<double> _diskHistory = new();

    private TrayIcon? _tray;
    private WidgetWindow? _widget;
    private SystemSnapshot? _last;
    private bool _exiting;
    private bool _syncing;
    private bool _trayHintShown;
    private bool _deepCleanOpen;
    private bool _startupOpen;
    private bool _diagnosticsOpen;
    private bool _largeFilesOpen;
    private bool _notesOpen;
    private bool _versionsOpen;

    private readonly UpdateService _updates = new();
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private DispatcherTimer? _updateTimer;
    private bool _updatesStarted;
    private bool _updateApplied;

    private static readonly Brush RamBrush = Freeze(0x38, 0xBD, 0xF8);
    private static readonly Brush CpuBrush = Freeze(0xFB, 0x92, 0x3C);
    private static readonly Brush DiskBrush = Freeze(0xA7, 0x8B, 0xFA);
    private static readonly Brush MutedBrush = Freeze(0x94, 0xA3, 0xB8);
    private static readonly Brush FailBrush = Freeze(0xEF, 0x44, 0x44);
    private static readonly Brush OkBrush = Freeze(0x22, 0xC5, 0x5E);

    public MainWindow(AppConfig config, MonitorEngine engine)
    {
        InitializeComponent();

        _config = config;
        _engine = engine;

        // O ranking de processos só interessa com o painel visível: enumerar
        // centenas de processos a cada segundo custa CPU e memória à toa.
        _engine.TrackProcesses = IsVisible;
        IsVisibleChanged += (_, _) =>
        {
            _engine.TrackProcesses = IsVisible;
            if (IsVisible && _last is not null) UpdateUi(_last);
        };

        ProcList.ItemsSource = _rows;
        LogList.ItemsSource = _log;

        _tray = new TrayIcon(ShowFromTray, () => _engine.OptimizeNow(), OpenDeepClean,
            OpenStartup, OpenDiagnostics, OpenLargeFiles, OpenBloatware, FlushDns,
            ToggleWidget, ToggleAutomation, OpenSettings, ExitApp, () => OpenNotes(),
            OpenVersions);
        Icon = _tray.WindowIcon;
        HeaderIcon.Source = _tray.WindowIcon;
        _tray.UpdateWidgetState(_config.Widget.Enabled);
        VersionText.Text = "v" + Updater.CurrentVersion;

        SyncFromConfig();
        HookToggles();

        if (!MonitorEngine.IsElevated) AdminBtn.Visibility = Visibility.Visible;

        _engine.SampleReady += OnSample;
        _engine.Optimized += OnOptimized;
        _engine.Notice += OnNotice;

        Loaded += OnLoaded;
        Closing += OnClosing;
        StateChanged += OnStateChanged;
        Closed += OnClosed;

        AddLog("Monitor iniciado.", MutedBrush);
        AddLog($"Limites: RAM {_config.Ram.Threshold:0}% · CPU {_config.Cpu.Threshold:0}% · " +
               $"Disco {_config.Disk.Threshold:0}%.", MutedBrush);

        RenderStatus();
    }

    // ---------------------------------------------------------------- eventos do motor

    private void OnSample(SystemSnapshot snapshot)
    {
        _last = snapshot;

        // Painel oculto na bandeja: evita custo de UI (medidores, texto e histórico)
        // a cada segundo. O widget e o motor continuam atualizando por conta própria.
        if (!IsVisible) return;

        if (!Dispatcher.CheckAccess())
        {
            Post(() =>
            {
                if (IsVisible) UpdateUi(snapshot);
            });
            return;
        }

        UpdateUi(snapshot);
    }

    private void Post(Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(action);
    }

    private void UpdateUi(SystemSnapshot snapshot)
    {
        CpuGauge.Value = snapshot.CpuPercent;
        RamGauge.Value = snapshot.RamPercent;
        DiskGauge.Value = snapshot.DiskUsedPercent;

        CpuInfo.Text = $"{snapshot.CpuCores} núcleos · limite {_config.Cpu.Threshold:0}%";
        RamInfo.Text = $"{snapshot.RamUsedMb / 1024:F1} / {snapshot.RamTotalMb / 1024:F1} GB · " +
                       $"limite {_config.Ram.Threshold:0}%";
        DiskInfo.Text = $"{snapshot.DiskFreeGb:F1} GB livres · limite {_config.Disk.Threshold:0}%";

        Push(_cpuHistory, snapshot.CpuPercent);
        Push(_ramHistory, snapshot.RamPercent);
        Push(_diskHistory, snapshot.DiskUsedPercent);

        // Painel oculto na bandeja: o gráfico e a lista de processos não são vistos
        // por ninguém — deixar de redesenhá-los a cada segundo economiza CPU.
        if (IsVisible)
        {
            Chart.SetSeries(new[]
            {
                new HistoryChart.Series("CPU", Color.FromRgb(0xFB, 0x92, 0x3C), _cpuHistory.ToArray(), _config.Cpu.Threshold),
                new HistoryChart.Series("RAM", Color.FromRgb(0x38, 0xBD, 0xF8), _ramHistory.ToArray(), _config.Ram.Threshold),
                new HistoryChart.Series("Disco", Color.FromRgb(0xA7, 0x8B, 0xFA), _diskHistory.ToArray(), _config.Disk.Threshold)
            });

            UpdateProcesses(snapshot);
        }

        RenderStatus();
    }

    private static void Push(List<double> history, double value)
    {
        history.Add(value);
        if (history.Count > HistorySize) history.RemoveAt(0);
    }

    private void UpdateProcesses(SystemSnapshot snapshot)
    {
        ProcCount.Text = $"{snapshot.ProcessCount} em execução";

        var ids = snapshot.TopProcesses.Select(p => p.Pid).ToHashSet();
        if (!ids.SetEquals(_rowMap.Keys))
        {
            _rows.Clear();
            _rowMap.Clear();

            foreach (var sample in snapshot.TopProcesses.OrderByDescending(p => p.RamMb))
            {
                var row = new ProcRow(sample.Pid, sample.Name, sample.RamMb, sample.CpuPercent);
                _rows.Add(row);
                _rowMap[sample.Pid] = row;
            }

            return;
        }

        foreach (var sample in snapshot.TopProcesses)
        {
            if (!_rowMap.TryGetValue(sample.Pid, out var row)) continue;
            row.RamMb = sample.RamMb;
            row.CpuPercent = sample.CpuPercent;
        }
    }

    private void OnOptimized(OptimizationResult result)
    {
        Post(() =>
        {
            var brush = result.Success ? BrushFor(result.Metric) : FailBrush;
            AddLog(result.Headline + " — " + result.Details, brush);

            var summary = $"{result.Headline} · {result.At:HH:mm}";
            switch (result.Metric)
            {
                case "RAM": RamLast.Text = summary; break;
                case "CPU": CpuLast.Text = summary; break;
                case "Disco": DiskLast.Text = summary; break;
                case "Limpeza": DiskLast.Text = summary; break;
                default:
                    RamLast.Text = CpuLast.Text = DiskLast.Text = summary;
                    break;
            }

            if (_config.NotifyOnAction && _tray is not null)
                _tray.ShowBalloon($"Guardião · {result.Metric}", result.Headline + "\n" + result.Details,
                    result.Success ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
        });
    }

    private void OnNotice(string message)
    {
        Post(() => AddLog(message, FailBrush));
    }

    private static Brush BrushFor(string metric) => metric switch
    {
        "RAM" => RamBrush,
        "CPU" => CpuBrush,
        "Disco" => DiskBrush,
        "Limpeza" => OkBrush,
        _ => OkBrush
    };

    // ---------------------------------------------------------------- ações da interface

    private void OptimizeNow_Click(object sender, RoutedEventArgs e)
    {
        _engine.OptimizeNow();
        AddLog("Otimização manual solicitada.", BlueBrush);
    }

    private void DeepClean_Click(object sender, RoutedEventArgs e) => OpenDeepClean();

    /// <summary>Abre a janela de limpeza profunda (também usada pela bandeja e pelo atalho --cleanup).</summary>
    public void OpenDeepClean()
    {
        if (Dispatcher.HasShutdownStarted || _deepCleanOpen) return;

        _deepCleanOpen = true;

        try
        {
            var dialog = new DeepCleanWindow(_config, _engine);

            if (IsVisible)
            {
                dialog.Owner = this;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                // Aberta pela bandeja com o painel oculto: centraliza na tela.
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ShowDialog();
        }
        finally
        {
            _deepCleanOpen = false;
        }
    }

    /// <summary>Abre o gerenciador de programas de inicialização.</summary>
    public void OpenStartup()
    {
        if (Dispatcher.HasShutdownStarted || _startupOpen) return;

        _startupOpen = true;

        try
        {
            var dialog = new StartupWindow();

            if (IsVisible)
            {
                dialog.Owner = this;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ShowDialog();
        }
        finally
        {
            _startupOpen = false;
        }
    }

    /// <summary>Abre a verificação de lentidão (inicialização, carga, disco, energia e limpeza).</summary>
    public void OpenDiagnostics()
    {
        if (Dispatcher.HasShutdownStarted || _diagnosticsOpen) return;

        _diagnosticsOpen = true;

        try
        {
            var dialog = new DiagnosticsWindow(_config, _engine);

            if (IsVisible)
            {
                dialog.Owner = this;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ShowDialog();

            if (dialog.OpenPanelRequested) ShowFromTray();
        }
        finally
        {
            _diagnosticsOpen = false;
        }
    }

    private void Diagnostics_Click(object sender, RoutedEventArgs e) => OpenDiagnostics();

    /// <summary>Abre a análise de arquivos grandes.</summary>
    public void OpenLargeFiles()
    {
        if (Dispatcher.HasShutdownStarted || _largeFilesOpen) return;

        _largeFilesOpen = true;

        try
        {
            var dialog = new LargeFilesWindow();

            if (IsVisible)
            {
                dialog.Owner = this;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ShowDialog();
        }
        finally
        {
            _largeFilesOpen = false;
        }
    }

    /// <summary>Esvazia o cache DNS e informa o resultado.</summary>
    public void FlushDns()
    {
        var ok = NativeMethods.FlushDnsCache();
        var message = ok ? "Cache DNS esvaziado." : "O Windows recusou esvaziar o cache DNS.";

        AddLog(message, ok ? OkBrush : FailBrush);
        _tray?.ShowBalloon("Guardião · Rede", message,
            ok ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
    }

    private void ToggleAutomation_Click(object sender, RoutedEventArgs e) => ToggleAutomation();

    private void ToggleWidget_Click(object sender, RoutedEventArgs e) => ToggleWidget();

    /// <summary>Mostra ou oculta o widget flutuante (também usado pela bandeja).</summary>
    public void ToggleWidget()
    {
        if (_widget is { IsVisible: true })
            HideWidget();
        else
            ShowWidget();
    }

    public void ShowWidget(bool persist = true)
    {
        if (_widget is null)
        {
            _widget = new WidgetWindow(_config, _engine, ShowFromTray, () => HideWidget());
            _widget.Closed += (_, _) => _widget = null;
        }

        if (!_widget.IsVisible) _widget.Show();

        if (persist)
        {
            _config.Widget.Enabled = true;
            ConfigStore.Save(_config);
        }

        _tray?.UpdateWidgetState(true);
    }

    public void HideWidget(bool persist = true)
    {
        _widget?.Hide();

        if (persist)
        {
            _config.Widget.Enabled = false;
            ConfigStore.Save(_config);
        }

        _tray?.UpdateWidgetState(false);
    }

    /// <summary>Reflete nas configurações o que foi salvo na tela de opções.</summary>
    private void ApplyWidgetSettings()
    {
        if (_config.Widget.Enabled && _widget is not { IsVisible: true })
            ShowWidget(persist: false);
        else if (!_config.Widget.Enabled && _widget is { IsVisible: true })
            HideWidget(persist: false);

        _widget?.ApplyConfig();
        _tray?.UpdateWidgetState(_widget is { IsVisible: true });
    }

    // ---------------------------------------------------------------- atualizações

    /// <summary>Inicia a verificação periódica (chamado uma vez pelo App).</summary>
    public void StartUpdates()
    {
        if (_updatesStarted) return;
        _updatesStarted = true;

        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _updateTimer.Tick += (_, _) => _ = MaybeCheckUpdatesAsync();
        _updateTimer.Start();

        _ = DelayedFirstCheckAsync();
    }

    private async Task DelayedFirstCheckAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(12));
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            await Dispatcher.InvokeAsync(() => _ = MaybeCheckUpdatesAsync());
        }
        catch
        {
            // encerrando
        }
    }

    private async Task MaybeCheckUpdatesAsync()
    {
        if (_updateApplied || !_config.Updates.Enabled) return;

        // Versão fixada: o usuário restaurou um backup e escolheu ficar nela.
        if (IsPinnedToCurrent()) return;

        var last = _config.Updates.LastCheckUtc;
        var interval = TimeSpan.FromHours(Math.Clamp(_config.Updates.CheckIntervalHours, 1, 168));

        if (last is not null && DateTime.UtcNow - last.Value < interval) return;

        await CheckUpdatesAsync(manual: false);
    }

    private bool IsPinnedToCurrent()
    {
        var pinned = _config.Updates.PinnedVersion;
        return !string.IsNullOrWhiteSpace(pinned) &&
               BackupStore.Normalize(pinned) == BackupStore.Normalize(Updater.CurrentVersion);
    }

    /// <summary>
    /// Consulta o GitHub Releases, baixa e aplica a versão nova. Devolve um texto
    /// para a tela de configurações (verificação manual).
    /// </summary>
    public async Task<string> CheckUpdatesAsync(bool manual)
    {
        if (_updateApplied) return "Atualização já aplicada — reiniciando.";

        if (!await _updateGate.WaitAsync(0))
            return "Já existe uma verificação de atualização em andamento.";

        try
        {
            _config.Updates.LastCheckUtc = DateTime.UtcNow;

            UpdateInfo? info;
            try
            {
                info = await _updates.CheckAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                return Finish($"Não foi possível verificar agora: {ex.Message}");
            }

            if (info is null)
                return Finish($"Você está na versão mais recente (v{Updater.CurrentVersion}).");

            AddLog($"Atualização v{info.Version} encontrada. Baixando…", BlueBrush);

            string file;
            try
            {
                file = await _updates.DownloadAsync(info, null, CancellationToken.None);
            }
            catch (Exception ex)
            {
                return Finish($"Não foi possível baixar a atualização v{info.Version}: {ex.Message}");
            }

            // Guarda as notas antes de reiniciar: o processo novo as mostra ao abrir.
            if (!string.IsNullOrWhiteSpace(info.Notes))
            {
                ReleaseNotesStore.Save(new ReleaseNotes
                {
                    Version = info.Version,
                    Title = info.Title,
                    Url = info.ReleaseUrl,
                    Body = info.Notes
                });
            }

            // Backup explícito da versão em uso e atualização explícita libera o "fixar".
            BackupStore.SaveCurrent();
            _config.Updates.PinnedVersion = null;

            if (!Updater.TryApply(file, App.ReleaseSingleInstanceForUpdate, out var error))
            {
                return Finish(
                    $"A atualização v{info.Version} foi baixada, mas não pôde ser aplicada: {error}. " +
                    $"Baixe manualmente em {info.ReleaseUrl}");
            }

            _updateApplied = true;
            _config.Updates.LastResult = $"Atualizado para v{info.Version}.";
            ConfigStore.Save(_config);

            AddLog($"Atualizado para v{info.Version}. Reiniciando…", OkBrush);
            _tray?.ShowBalloon("Guardião atualizado",
                $"Versão v{info.Version} instalada. Reiniciando…");

            await Task.Delay(1200);
            ExitApp();
            return _config.Updates.LastResult;
        }
        finally
        {
            _updateGate.Release();
        }

        string Finish(string message)
        {
            _config.Updates.LastResult = message;
            ConfigStore.Save(_config);

            if (manual) AddLog(message, MutedBrush);
            return message;
        }
    }

    /// <summary>Aviso exibido quando o app foi reiniciado por uma atualização.</summary>
    public void ShowUpdatedNotice()
    {
        AddLog($"Atualizado para v{Updater.CurrentVersion}.", OkBrush);
        _tray?.ShowBalloon("Guardião de Recursos",
            $"Atualizado para v{Updater.CurrentVersion}.");

        if (ReleaseNotesStore.ShouldAutoShow(Updater.CurrentVersion))
            Dispatcher.BeginInvoke(() => OpenNotes(auto: true));
    }

    /// <summary>Aviso exibido quando o app voltou para uma versão anterior.</summary>
    public void ShowRestoredNotice()
    {
        AddLog($"Versão restaurada: v{Updater.CurrentVersion}.", OkBrush);
        _tray?.ShowBalloon("Guardião de Recursos",
            $"Você está de volta na v{Updater.CurrentVersion}. " +
            "As atualizações automáticas ficam pausadas até você retomar.");
    }

    /// <summary>Abre a tela de backups e versões.</summary>
    public void OpenVersions()
    {
        if (Dispatcher.HasShutdownStarted || _versionsOpen) return;

        _versionsOpen = true;

        try
        {
            var dialog = new VersionsWindow(_config);

            if (IsVisible)
            {
                dialog.Owner = this;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ShowDialog();
        }
        finally
        {
            _versionsOpen = false;
        }
    }

    /// <summary>
    /// Abre as notas da versão instalada. Com <paramref name="auto"/>, marca que
    /// elas já foram mostradas depois da atualização.
    /// </summary>
    public void OpenNotes(bool auto = false)
    {
        if (Dispatcher.HasShutdownStarted || _notesOpen) return;

        _notesOpen = true;

        try
        {
            var dialog = new NotesWindow(auto);

            if (IsVisible)
            {
                dialog.Owner = this;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            dialog.ShowDialog();
        }
        finally
        {
            _notesOpen = false;
        }
    }

    private void ToggleAutomation()
    {
        _engine.AutomationEnabled = !_engine.AutomationEnabled;
        _tray?.UpdateAutomationState(_engine.AutomationEnabled);
        AddLog(_engine.AutomationEnabled
            ? "Automação retomada."
            : "Automação pausada — as métricas continuam sendo exibidas.", MutedBrush);
        RenderStatus();
    }

    private void ToolsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.ContextMenu is null) return;
        btn.ContextMenu.PlacementTarget = btn;
        btn.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        btn.ContextMenu.IsOpen = true;
    }

    private bool _bloatwareOpen;
    public void OpenBloatware()
    {
        if (Dispatcher.HasShutdownStarted || _bloatwareOpen) return;
        _bloatwareOpen = true;
        try
        {
            var dialog = new BloatwareWindow();
            if (IsVisible) { dialog.Owner = this; dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            else { dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen; }
            dialog.ShowDialog();
        }
        finally { _bloatwareOpen = false; }
    }

    private void Bloatware_Click(object sender, RoutedEventArgs e) => OpenBloatware();
    private void Startup_Click(object sender, RoutedEventArgs e) => OpenStartup();
    private void LargeFiles_Click(object sender, RoutedEventArgs e) => OpenLargeFiles();
    private void FlushDnsMenu_Click(object sender, RoutedEventArgs e) => FlushDns();

    private async void Boost_Click(object sender, RoutedEventArgs e)
    {
        AddLog("Boost solicitado (RAM + prioridade/eficiência de CPU)…", MutedBrush);
        try
        {
            await Task.WhenAll(_engine.OptimizeRamNow(), _engine.OptimizeCpuNow());
            AddLog("Boost concluído (RAM/CPU).", OkBrush);
        }
        catch (Exception ex)
        {
            AddLog("Boost falhou: " + ex.Message, FailBrush);
        }
    }
    private async void RenewIp_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Isso vai liberar e renovar o endereço IP e limpar o cache DNS.\n" +
            "A conexão pode cair por alguns segundos. Continuar?",
            "Renovar IP", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        AddLog("Renovando conexão de rede (IP/DNS)…", MutedBrush);
        var result = await Task.Run(() => NetworkTools.RenewIp());
        AddLog(result.Headline + " — " + result.Details, result.Success ? OkBrush : FailBrush);
        if (_config.NotifyOnAction && _tray is not null)
            _tray.ShowBalloon("Guardião · Rede", result.Headline + "\n" + result.Details,
                result.Success ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
    }

    private async void ResetNetwork_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(this,
            "Redefinir a pilha de rede (Winsock/TCP-IP) pode resolver falhas de conexão, " +
            "mas remove personalizações de rede e EXIGE REINICIAR o computador.\n\n" +
            "O Windows pode pedir permissão de administrador. Continuar?",
            "Redefinir rede (avançado)", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        AddLog("Redefinindo pilha de rede (Winsock/TCP-IP)…", MutedBrush);
        var result = await Task.Run(() => NetworkTools.ResetStack());
        AddLog(result.Headline + " — " + result.Details, result.Success ? OkBrush : FailBrush);
        MessageBox.Show(this, result.Headline + "\n\n" + result.Details + (result.Success ? "\n\nReinicie o computador para concluir." : ""),
            "Redefinir rede", MessageBoxButton.OK,
            result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
    private void OpenSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings()
    {
        var dialog = new SettingsWindow(_config, () => CheckUpdatesAsync(manual: true), _engine) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        ConfigStore.Save(_config);
        ConfigStore.ApplyStartup(_config.StartWithWindows);

        _engine.ApplyConfig();
        SyncFromConfig();

        AddLog($"Configurações salvas · coleta a cada {_config.SampleIntervalMs / 1000d:0.#}s.", MutedBrush);

        var weekly = _config.WeeklyCleanup;
        if (!weekly.Enabled)
        {
            AddLog("Limpeza semanal desativada.", MutedBrush);
        }
        else if (weekly.NextRunUtc is { } next)
        {
            AddLog($"Limpeza semanal ativa · próxima em {next.ToLocalTime():dd/MM HH:mm}.", MutedBrush);
        }
        else
        {
            AddLog("Limpeza semanal ativa · a contagem começa agora.", MutedBrush);
        }

        ApplyWidgetSettings();

        RenderStatus();
    }

    private void HookToggles()
    {
        RamToggle.Checked += (_, _) => SetRuleEnabled("RAM", true);
        RamToggle.Unchecked += (_, _) => SetRuleEnabled("RAM", false);
        CpuToggle.Checked += (_, _) => SetRuleEnabled("CPU", true);
        CpuToggle.Unchecked += (_, _) => SetRuleEnabled("CPU", false);
        DiskToggle.Checked += (_, _) => SetRuleEnabled("Disco", true);
        DiskToggle.Unchecked += (_, _) => SetRuleEnabled("Disco", false);
    }

    private void SetRuleEnabled(string metric, bool enabled)
    {
        if (_syncing) return;

        switch (metric)
        {
            case "RAM": _config.Ram.Enabled = enabled; break;
            case "CPU": _config.Cpu.Enabled = enabled; break;
            case "Disco": _config.Disk.Enabled = enabled; break;
        }

        ConfigStore.Save(_config);
        AddLog($"Otimização automática de {metric} {(enabled ? "ativada" : "desativada")}.", MutedBrush);
    }

    private void SyncFromConfig()
    {
        _syncing = true;

        CpuGauge.Threshold = _config.Cpu.Threshold;
        RamGauge.Threshold = _config.Ram.Threshold;
        DiskGauge.Threshold = _config.Disk.Threshold;

        CpuToggle.IsChecked = _config.Cpu.Enabled;
        RamToggle.IsChecked = _config.Ram.Enabled;
        DiskToggle.IsChecked = _config.Disk.Enabled;

        DiskGauge.Title = "Disco " + SystemMonitor.ResolveDrive(_config.Disk.Drive).TrimEnd('\\');

        HeaderSub.Text = $"Monitorando em tempo real · coleta a cada {_config.SampleIntervalMs / 1000d:0.#}s";

        AdminBtn.Visibility = MonitorEngine.IsElevated ? Visibility.Collapsed : Visibility.Visible;

        _syncing = false;
    }

    private void LowerSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ProcList.SelectedItem is not ProcRow row) return;

        try
        {
            using var process = Process.GetProcessById(row.Pid);
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
            AddLog($"Prioridade reduzida manualmente: {row.Name} ({row.Pid}).", CpuBrush);
        }
        catch (Exception ex)
        {
            AddLog($"Não foi possível alterar {row.Name}: {ex.Message}", FailBrush);
        }
    }

    private readonly HashSet<int> _frozenPids = new();

    private void FreezeSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ProcList.SelectedItem is not ProcRow row) return;

        try
        {
            if (_frozenPids.Contains(row.Pid))
            {
                if (NativeMethods.TryResumeProcess(row.Pid))
                {
                    _frozenPids.Remove(row.Pid);
                    AddLog($"Processo descongelado: {row.Name} ({row.Pid}).", OkBrush);
                    FreezeBtn.Content = "Congelar";
                }
                else
                {
                    AddLog($"Não foi possível descongelar {row.Name} ({row.Pid}).", FailBrush);
                }
            }
            else
            {
                if (row.Pid == Environment.ProcessId)
                {
                    AddLog("Não é seguro congelar o próprio Guardião.", FailBrush);
                    return;
                }

                if (NativeMethods.TrySuspendProcess(row.Pid))
                {
                    _frozenPids.Add(row.Pid);
                    AddLog($"Processo congelado (pausado): {row.Name} ({row.Pid}). Use \"Congelar\" novamente para retomar.", MutedBrush);
                    FreezeBtn.Content = "Descongelar";
                }
                else
                {
                    AddLog($"Não foi possível congelar {row.Name} ({row.Pid}).", FailBrush);
                }
            }
        }
        catch (Exception ex)
        {
            AddLog($"Falha ao congelar/descongelar {row.Name}: {ex.Message}", FailBrush);
        }
    }

    private void ProcList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (ProcList.SelectedItem is ProcRow row && _frozenPids.Contains(row.Pid))
            FreezeBtn.Content = "Descongelar";
        else
            FreezeBtn.Content = "Congelar";
    }

    private void KillSelected_Click(object sender, RoutedEventArgs e)
    {
        if (ProcList.SelectedItem is not ProcRow row) return;

        var answer = MessageBox.Show(this,
            $"Encerrar \"{row.Name}\" (PID {row.Pid})?\n\n" +
            "Isso fecha o programa de forma imediata e pode causar perda de dados não salvos.",
            "Encerrar processo", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes) return;

        try
        {
            using var process = Process.GetProcessById(row.Pid);
            process.Kill(entireProcessTree: false);
            _frozenPids.Remove(row.Pid);
            AddLog($"Processo encerrado manualmente: {row.Name} ({row.Pid}).", FailBrush);
        }
        catch (Exception ex)
        {
            AddLog($"Não foi possível encerrar {row.Name}: {ex.Message}", FailBrush);
        }
    }
    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ConfigStore.Folder}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AddLog("Falha ao abrir a pasta: " + ex.Message, FailBrush);
        }
    }

    private void RestartAdmin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            ExitApp();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Não foi possível elevar os privilégios:\n" + ex.Message,
                "Guardião de Recursos", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------------------------------------------------------- bandeja / janela

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _engine.TrackProcesses = IsVisible;
        _engine.Start();
        RenderStatus();

        if (_config.Widget.Enabled && _widget is null)
            ShowWidget(persist: false);
    }

    private void OnStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized && _config.MinimizeToTray)
            HideToTray();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;

        if (_config.MinimizeToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _exiting = true;
        _engine.Dispose();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _engine.SampleReady -= OnSample;
        _engine.Optimized -= OnOptimized;
        _engine.Notice -= OnNotice;
        _updateTimer?.Stop();
        _widget?.Close();
        _widget = null;
        _tray?.Dispose();
        _engine.Dispose();

        if (!_exiting) Application.Current.Shutdown();
    }

    private void HideToTray()
    {
        Hide();

        if (_trayHintShown || _tray is null) return;
        _trayHintShown = true;
        _tray.ShowBalloon("Guardião de Recursos",
            "Continuo monitorando em segundo plano. Clique duas vezes no ícone para voltar.");
    }

    public void ShowFromTray()
    {
        if (Dispatcher.HasShutdownStarted) return;

        Show();
        WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    public void StartHidden()
    {
        _engine.Start();
        HideToTray();
    }

    /// <summary>Encerra o app depois de restaurar um backup (o executável novo assume).</summary>
    public void ExitForRestore()
    {
        _exiting = true;
        _updateTimer?.Stop();
        _engine.Dispose();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }

    private void ExitApp()
    {
        _exiting = true;
        _updateTimer?.Stop();
        _engine.Dispose();
        _tray?.Dispose();
        Application.Current.Shutdown();
    }

    private void RenderStatus()
    {
        var auto = _engine.AutomationEnabled ? "Automação ativa" : "Automação pausada";
        var parts = new List<string> { auto };

        if (_last is not null)
        {
            parts.Add($"{_last.ProcessCount} processos");
            parts.Add($"{_last.DiskName.TrimEnd('\\')}: {_last.DiskFreeGb:F1} GB livres");

            var uptime = _last.Uptime;
            parts.Add(uptime.Days > 0
                ? $"ligado há {uptime.Days}d {uptime.Hours}h"
                : $"ligado há {uptime.Hours}h {uptime.Minutes}min");
        }

        if (!MonitorEngine.IsElevated) parts.Add("sem privilégios de administrador");

        StatusText.Text = string.Join("   ·   ", parts);
        PauseBtn.Content = _engine.AutomationEnabled ? "Pausar automação" : "Retomar automação";
    }

    private void AddLog(string text, Brush accent)
    {
        _log.Insert(0, new LogItem(DateTime.Now.ToString("HH:mm:ss"), text, accent));

        while (_log.Count > 300) _log.RemoveAt(_log.Count - 1);
    }

    private static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static readonly Brush BlueBrush = Freeze(0x60, 0xA5, 0xFA);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        NativeMethods.UseDarkTitleBar(handle);
    }
}
