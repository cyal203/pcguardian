using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using PcGuardian.Core;

namespace PcGuardian;

public partial class SettingsWindow : Window
{
    private readonly AppConfig _config;
    private readonly Func<Task<string>>? _checkUpdates;
    private readonly MonitorEngine? _engine;

    public SettingsWindow(AppConfig config, Func<Task<string>>? checkUpdates = null, MonitorEngine? engine = null)
    {
        InitializeComponent();
        _config = config;
        _checkUpdates = checkUpdates;
        _engine = engine;

        if (_checkUpdates is null) CheckUpdatesBtn.Visibility = Visibility.Collapsed;
        if (_engine is null) DiagnosticsRow.Visibility = Visibility.Collapsed;

        if (App.AppIcon is not null) Icon = App.AppIcon;

        LoadFrom(_config);
    }

    private void LoadFrom(AppConfig c)
    {
        SampleSeconds.Text = (c.SampleIntervalMs / 1000d).ToString("0.#", CultureInfo.CurrentCulture);
        StartWithWindowsChk.IsChecked = c.StartWithWindows;
        StartMinimizedChk.IsChecked = c.StartMinimized;
        MinimizeToTrayChk.IsChecked = c.MinimizeToTray;
        NotifyChk.IsChecked = c.NotifyOnAction;

        RamEnabled.IsChecked = c.Ram.Enabled;
        RamThreshold.Text = c.Ram.Threshold.ToString("0.#", CultureInfo.CurrentCulture);
        RamConsecutive.Text = c.Ram.Consecutive.ToString(CultureInfo.CurrentCulture);
        RamCooldown.Text = c.Ram.CooldownSeconds.ToString(CultureInfo.CurrentCulture);
        RamTrim.IsChecked = c.Ram.TrimWorkingSets;
        RamPurge.IsChecked = c.Ram.PurgeStandbyList;
        RamMinWs.Text = c.Ram.MinWorkingSetMb.ToString(CultureInfo.CurrentCulture);

        CpuEnabled.IsChecked = c.Cpu.Enabled;
        CpuThreshold.Text = c.Cpu.Threshold.ToString("0.#", CultureInfo.CurrentCulture);
        CpuConsecutive.Text = c.Cpu.Consecutive.ToString(CultureInfo.CurrentCulture);
        CpuCooldown.Text = c.Cpu.CooldownSeconds.ToString(CultureInfo.CurrentCulture);
        CpuLower.IsChecked = c.Cpu.LowerPriority;
        CpuEfficiency.IsChecked = c.Cpu.UseEfficiencyMode;
        CpuProcThreshold.Text = c.Cpu.ProcessCpuThreshold.ToString("0.#", CultureInfo.CurrentCulture);
        CpuMax.Text = c.Cpu.MaxProcesses.ToString(CultureInfo.CurrentCulture);
        CpuRestore.Text = c.Cpu.RestorePriorityAfterSeconds.ToString(CultureInfo.CurrentCulture);

        DiskEnabled.IsChecked = c.Disk.Enabled;
        DiskThreshold.Text = c.Disk.Threshold.ToString("0.#", CultureInfo.CurrentCulture);
        DiskConsecutive.Text = c.Disk.Consecutive.ToString(CultureInfo.CurrentCulture);
        DiskCooldown.Text = c.Disk.CooldownSeconds.ToString(CultureInfo.CurrentCulture);
        DiskDrive.Text = c.Disk.Drive;
        DiskUserTemp.IsChecked = c.Disk.CleanUserTemp;
        DiskWinTemp.IsChecked = c.Disk.CleanWindowsTemp;
        DiskRecycle.IsChecked = c.Disk.EmptyRecycleBin;
        DiskBrowserCaches.IsChecked = c.Disk.CleanBrowserCaches;
        DiskAge.Text = c.Disk.MinFileAgeHours.ToString(CultureInfo.CurrentCulture);

        WeeklyEnabled.IsChecked = c.WeeklyCleanup.Enabled;
        WeeklyRecycle.IsChecked = c.WeeklyCleanup.IncludeRecycleBin;
        UpdateWeeklyInfo(c.WeeklyCleanup);

        WidgetEnabled.IsChecked = c.Widget.Enabled;
        WidgetTop.IsChecked = c.Widget.AlwaysOnTop;
        WidgetCollapsed.IsChecked = c.Widget.Collapsed;
        WidgetAutoDock.IsChecked = c.Widget.AutoDock;
        WidgetOpacity.Value = Math.Clamp(c.Widget.Opacity, 0.2, 1.0) * 100;
        WidgetOpacityText.Text = $"{WidgetOpacity.Value:0}%";

        UpdateEnabled.IsChecked = c.Updates.Enabled;
        UpdateVersion.Text = $"Versão atual: v{Updater.CurrentVersion}";
        UpdateStatus.Text = string.IsNullOrWhiteSpace(c.Updates.LastResult)
            ? "Nunca verificada."
            : c.Updates.LastResult;

        RefreshPin();
    }

    private void RefreshPin()
    {
        var pinned = _config.Updates.PinnedVersion;
        var active = !string.IsNullOrWhiteSpace(pinned) &&
                     BackupStore.Normalize(pinned) == BackupStore.Normalize(Updater.CurrentVersion);

        PinRow.Visibility = active ? Visibility.Visible : Visibility.Collapsed;

        if (active)
        {
            PinText.Text = $"Você está na v{Updater.CurrentVersion} por escolha. " +
                           "Retome para voltar a receber versões novas automaticamente.";
        }
    }

    private void Unpin_Click(object sender, RoutedEventArgs e)
    {
        _config.Updates.PinnedVersion = null;
        ConfigStore.Save(_config);
        RefreshPin();
        UpdateStatus.Text = "Atualizações automáticas retomadas.";
    }

    private void OpenVersions_Click(object sender, RoutedEventArgs e)
    {
        new VersionsWindow(_config) { Owner = this }.ShowDialog();
        RefreshPin();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_checkUpdates is null) return;

        CheckUpdatesBtn.IsEnabled = false;
        UpdateStatus.Text = "Verificando…";

        try
        {
            UpdateStatus.Text = await _checkUpdates();
        }
        catch (Exception ex)
        {
            UpdateStatus.Text = "Falha na verificação: " + ex.Message;
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private void OpenDiagnostics_Click(object sender, RoutedEventArgs e) =>
        new DiagnosticsWindow(_config, _engine) { Owner = this }.ShowDialog();

    private void OpenStartup_Click(object sender, RoutedEventArgs e) =>
        new StartupWindow { Owner = this }.ShowDialog();

    private void OpenLargeFiles_Click(object sender, RoutedEventArgs e) =>
        new LargeFilesWindow { Owner = this }.ShowDialog();

    private void OpenBloatware_Click(object sender, RoutedEventArgs e) =>
        new BloatwareWindow { Owner = this }.ShowDialog();

    private void OpenNotes_Click(object sender, RoutedEventArgs e) =>
        new NotesWindow { Owner = this }.ShowDialog();

    private void FlushDns_Click(object sender, RoutedEventArgs e)
    {
        var ok = NativeMethods.FlushDnsCache();

        DnsStatus.Text = ok
            ? "Cache DNS esvaziado agora."
            : "O Windows recusou esvaziar o cache DNS.";
    }

    private void WidgetOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (WidgetOpacityText is not null)
            WidgetOpacityText.Text = $"{e.NewValue:0}%";
    }

    private void UpdateWeeklyInfo(WeeklyCleanupRule rule)
    {
        if (!rule.Enabled)
        {
            WeeklyInfo.Text = "Limpeza semanal desativada.";
            return;
        }

        if (rule.LastRunUtc is null)
        {
            WeeklyInfo.Text = "A primeira limpeza acontece 7 dias após a ativação.";
            return;
        }

        var last = rule.LastRunUtc.Value.ToLocalTime();
        var next = last.Add(rule.Interval);

        var text = $"Última: {last:dd/MM/yyyy HH:mm} · Próxima: {next:dd/MM/yyyy HH:mm}";
        if (!string.IsNullOrWhiteSpace(rule.LastResult))
            text += $"\n{rule.LastResult}";

        WeeklyInfo.Text = text;
    }

    private void Nav_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (NavList?.SelectedItem is not System.Windows.Controls.ListBoxItem item) return;
        var tag = item.Tag as string;
        if (string.IsNullOrWhiteSpace(tag)) return;

        foreach (var name in new[] { "SecGeral", "SecFerramentas", "SecWidget", "SecUpdates", "SecRam", "SecCpu", "SecDisk", "SecWeekly" })
        {
            if (FindName(name) is UIElement el)
                el.Visibility = name == tag ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void Defaults_Click(object sender, RoutedEventArgs e) => LoadFrom(new AppConfig());

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var errors = new List<string>();

        var sampleSeconds = Num(SampleSeconds, "Intervalo de coleta (s)", 0.5, 10, errors);
        var ramThreshold = Num(RamThreshold, "Limite de RAM (%)", 20, 98, errors);
        var ramConsecutive = Int(RamConsecutive, "Leituras consecutivas de RAM", 1, 30, errors);
        var ramCooldown = Int(RamCooldown, "Espera de RAM (s)", 15, 3600, errors);
        var ramMinWs = Int(RamMinWs, "Working set mínimo (MB)", 8, 2048, errors);

        var cpuThreshold = Num(CpuThreshold, "Limite de CPU (%)", 20, 98, errors);
        var cpuConsecutive = Int(CpuConsecutive, "Leituras consecutivas de CPU", 1, 30, errors);
        var cpuCooldown = Int(CpuCooldown, "Espera de CPU (s)", 15, 3600, errors);
        var cpuProc = Num(CpuProcThreshold, "Consumo mínimo por processo (%)", 2, 90, errors);
        var cpuMax = Int(CpuMax, "Máximo de processos", 1, 16, errors);
        var cpuRestore = Int(CpuRestore, "Restaurar prioridade após (s)", 15, 3600, errors);

        var diskThreshold = Num(DiskThreshold, "Limite de disco (%)", 40, 99, errors);
        var diskConsecutive = Int(DiskConsecutive, "Leituras consecutivas de disco", 1, 30, errors);
        var diskCooldown = Int(DiskCooldown, "Espera de disco (s)", 30, 7200, errors);
        var diskAge = Int(DiskAge, "Idade mínima dos arquivos (h)", 0, 720, errors);

        var drive = DiskDrive.Text.Trim();
        if (drive.Length > 0)
        {
            var resolved = SystemMonitor.ResolveDrive(drive);
            if (!Directory.Exists(resolved))
                errors.Add($"Unidade de disco não encontrada: {drive}");
            else
                drive = resolved;
        }

        if (errors.Count > 0)
        {
            MessageBox.Show(this,
                "Corrija os campos abaixo antes de salvar:\n\n• " + string.Join("\n• ", errors),
                "Configurações", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _config.SampleIntervalMs = (int)Math.Round(sampleSeconds * 1000);
        _config.StartWithWindows = StartWithWindowsChk.IsChecked == true;
        _config.StartMinimized = StartMinimizedChk.IsChecked == true;
        _config.MinimizeToTray = MinimizeToTrayChk.IsChecked == true;
        _config.NotifyOnAction = NotifyChk.IsChecked == true;

        _config.Ram.Enabled = RamEnabled.IsChecked == true;
        _config.Ram.Threshold = ramThreshold;
        _config.Ram.Consecutive = ramConsecutive;
        _config.Ram.CooldownSeconds = ramCooldown;
        _config.Ram.TrimWorkingSets = RamTrim.IsChecked == true;
        _config.Ram.PurgeStandbyList = RamPurge.IsChecked == true;
        _config.Ram.MinWorkingSetMb = ramMinWs;

        _config.Cpu.Enabled = CpuEnabled.IsChecked == true;
        _config.Cpu.Threshold = cpuThreshold;
        _config.Cpu.Consecutive = cpuConsecutive;
        _config.Cpu.CooldownSeconds = cpuCooldown;
        _config.Cpu.LowerPriority = CpuLower.IsChecked == true;
        _config.Cpu.UseEfficiencyMode = CpuEfficiency.IsChecked == true;
        _config.Cpu.ProcessCpuThreshold = cpuProc;
        _config.Cpu.MaxProcesses = cpuMax;
        _config.Cpu.RestorePriorityAfterSeconds = cpuRestore;

        _config.Disk.Enabled = DiskEnabled.IsChecked == true;
        _config.Disk.Threshold = diskThreshold;
        _config.Disk.Consecutive = diskConsecutive;
        _config.Disk.CooldownSeconds = diskCooldown;
        _config.Disk.Drive = drive;
        _config.Disk.CleanUserTemp = DiskUserTemp.IsChecked == true;
        _config.Disk.CleanWindowsTemp = DiskWinTemp.IsChecked == true;
        _config.Disk.EmptyRecycleBin = DiskRecycle.IsChecked == true;
        _config.Disk.CleanBrowserCaches = DiskBrowserCaches.IsChecked == true;
        _config.Disk.MinFileAgeHours = diskAge;

        _config.WeeklyCleanup.Enabled = WeeklyEnabled.IsChecked == true;
        _config.WeeklyCleanup.IncludeRecycleBin = WeeklyRecycle.IsChecked == true;

        _config.Widget.Enabled = WidgetEnabled.IsChecked == true;
        _config.Widget.AlwaysOnTop = WidgetTop.IsChecked == true;
        _config.Widget.Collapsed = WidgetCollapsed.IsChecked == true;
        _config.Widget.AutoDock = WidgetAutoDock.IsChecked == true;
        _config.Widget.Opacity = Math.Clamp(WidgetOpacity.Value / 100.0, 0.2, 1.0);

        _config.Updates.Enabled = UpdateEnabled.IsChecked == true;

        ConfigStore.Normalize(_config);

        // Em modo modal (uso normal) devolve o resultado; no atalho --settings apenas fecha.
        try
        {
            DialogResult = true;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }

    private static double Num(TextBox box, string label, double min, double max, List<string> errors)
    {
        var text = box.Text.Trim();

        var parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value)
                     || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

        if (!parsed)
        {
            errors.Add($"{label}: informe um número.");
            return min;
        }

        if (value < min || value > max)
        {
            errors.Add($"{label}: use um valor entre {min:0.#} e {max:0.#}.");
            return min;
        }

        return value;
    }

    private static int Int(TextBox box, string label, int min, int max, List<string> errors)
        => (int)Math.Round(Num(box, label, min, max, errors));

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
    }
}
