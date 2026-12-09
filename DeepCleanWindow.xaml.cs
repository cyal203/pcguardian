using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using PcGuardian.Core;
using PcGuardian.Ui;

namespace PcGuardian;

public partial class DeepCleanWindow : Window
{
    private readonly AppConfig _config;
    private readonly MonitorEngine _engine;
    private readonly DeepCleaner _cleaner;
    private readonly ObservableCollection<CleanupRow> _rows = new();

    private bool _busy;
    private bool _closed;
    private bool _allSelected = true;

    private static readonly Brush OkText = Freeze(0x86, 0xEF, 0xAC);
    private static readonly Brush WarnText = Freeze(0xFD, 0xE6, 0x8A);
    private static readonly Brush OkPanel = Freeze(0x0F, 0x2A, 0x1A);
    private static readonly Brush WarnPanel = Freeze(0x2A, 0x1F, 0x0B);
    private static readonly Brush OkBorder = Freeze(0x14, 0x53, 0x2D);
    private static readonly Brush WarnBorder = Freeze(0x78, 0x4A, 0x0F);

    public DeepCleanWindow(AppConfig config, MonitorEngine engine)
    {
        InitializeComponent();

        _config = config;
        _engine = engine;
        _cleaner = new DeepCleaner(config);

        if (App.AppIcon is not null)
        {
            Icon = App.AppIcon;
            HeaderIcon.Source = App.AppIcon;
        }

        foreach (var target in _cleaner.Catalog())
            _rows.Add(new CleanupRow(target));

        var view = new ListCollectionView(_rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CleanupRow.Group)));
        Items.ItemsSource = view;

        if (config.Disk.MinFileAgeHours <= 0)
        {
            RecentChk.IsChecked = true;
            RecentChk.IsEnabled = false;
            RecentChk.Content = "Incluir todos os arquivos (sem idade mínima)";
        }
        else
        {
            RecentChk.IsChecked = false;
            RecentChk.Content = $"Incluir arquivos recentes (menos de {config.Disk.MinFileAgeHours} h)";
        }

        foreach (var row in _rows)
        {
            row.SelectionChanged += (_, _) => UpdateTotals();
            row.ApplyRestrictions();
            row.IsSelected = !row.IsAdminBlocked;
        }

        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _closed = true;

        UpdateTotals();
    }

    // ------------------------------------------------------------- medição

    private TimeSpan CurrentMinAge()
    {
        if (RecentChk.IsChecked == true) return TimeSpan.Zero;
        return TimeSpan.FromHours(Math.Max(1, _config.Disk.MinFileAgeHours));
    }

    private async Task RefreshAsync()
    {
        if (_busy || _closed) return;

        _busy = true;
        ResultBanner.Visibility = Visibility.Collapsed;
        SetBusy(true);

        var minAge = CurrentMinAge();
        var rows = _rows.ToList();

        foreach (var row in rows)
            row.MarkScanning();

        await Task.Run(() =>
        {
            foreach (var row in rows)
            {
                if (_closed) return;

                var result = _cleaner.Scan(row.Target, minAge);

                Dispatcher.BeginInvoke(() =>
                {
                    if (_closed) return;
                    row.ApplyScan(result);
                    UpdateTotals();
                });
            }
        });

        if (_closed) return;

        _busy = false;
        SetBusy(false);
        UpdateTotals();
    }

    // ------------------------------------------------------------- limpeza

    private async void Clean_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        var selected = _rows.Where(r => r.IsSelected && r.CanSelect).ToList();
        if (selected.Count == 0) return;

        var bytes = selected.Sum(r => r.Bytes);
        var files = selected.Sum(r => r.Files);

        var estimate = bytes > 0
            ? $"Estimativa: {Optimizer.FormatBytes(bytes)} em {files:N0} arquivo(s).\n\n"
            : "";

        var answer = MessageBox.Show(this,
            $"Limpar {selected.Count} categoria(s)?\n\n{estimate}" +
            "Cookies, senhas, favoritos e histórico dos navegadores não são apagados.\n\n" +
            "Continuar?",
            "Limpeza profunda", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        _busy = true;
        ResultBanner.Visibility = Visibility.Collapsed;
        SetBusy(true);

        var minAge = CurrentMinAge();
        var results = new List<CleanupItemResult>();
        var started = DateTime.UtcNow;

        await Task.Run(() =>
        {
            foreach (var row in selected)
            {
                if (_closed) return;

                Dispatcher.BeginInvoke(() =>
                {
                    if (!_closed) row.MarkCleaning();
                });

                var result = _cleaner.Clean(row.Target, minAge);

                lock (results) results.Add(result);

                Dispatcher.BeginInvoke(() =>
                {
                    if (_closed) return;
                    row.ApplyClean(result);
                    UpdateTotals();
                });
            }
        });

        if (_closed) return;

        _busy = false;
        SetBusy(false);
        UpdateTotals();

        var report = new DeepCleanReport
        {
            Items = results.ToList(),
            Execute = true,
            Duration = DateTime.UtcNow - started
        };

        ShowBanner(report);

        // Painel principal: histórico em tela/arquivo, rodapé e notificação.
        try { _engine.ReportResult(report.ToOptimizationResult()); }
        catch { /* a tela de limpeza não deve falhar por causa do painel */ }
    }

    private void ShowBanner(DeepCleanReport report)
    {
        var parts = new List<string>
        {
            report.Bytes > 0
                ? $"{Optimizer.FormatBytes(report.Bytes)} liberados em {report.Files:N0} arquivo(s)."
                : "Nada para limpar nas categorias selecionadas."
        };

        if (report.Skipped > 0) parts.Add($"{report.Skipped} arquivo(s) em uso foram mantidos.");

        var blocked = report.Items.Count(i => i.Blocked);
        if (blocked > 0) parts.Add($"{blocked} categoria(s) pulada(s) porque o programa estava aberto.");

        var failures = report.Items.Count(i => !i.Success);
        if (failures > 0) parts.Add($"{failures} categoria(s) falharam por permissão ou arquivos em uso.");

        var ok = report.Bytes > 0 && failures == 0 && blocked == 0;

        ResultText.Text = "✔ " + string.Join(" ", parts);
        ResultText.Foreground = ok ? OkText : WarnText;
        ResultBanner.Background = ok ? OkPanel : WarnPanel;
        ResultBanner.BorderBrush = ok ? OkBorder : WarnBorder;
        ResultBanner.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------- ações

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        _allSelected = !_allSelected;

        foreach (var row in _rows.Where(r => r.CanSelect))
            row.IsSelected = _allSelected;

        SelectAllBtn.Content = _allSelected ? "Desmarcar todos" : "Marcar todos";
        UpdateTotals();
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = "--cleanup"
            });

            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this,
                "Não foi possível reiniciar como administrador:\n" + ex.Message,
                "Limpeza profunda", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ------------------------------------------------------------- estado

    private void SetBusy(bool busy)
    {
        RefreshBtn.IsEnabled = !busy;
        SelectAllBtn.IsEnabled = !busy;
        RecentChk.IsEnabled = !busy && _config.Disk.MinFileAgeHours > 0;
        AdminBtn.IsEnabled = !busy;
        CleanBtn.IsEnabled = !busy && _rows.Any(r => r.IsSelected && r.CanSelect);
    }

    private void UpdateTotals()
    {
        long bytes = 0;
        var files = 0;
        var selected = 0;

        foreach (var row in _rows)
        {
            if (!row.IsSelected || !row.CanSelect) continue;

            selected++;
            bytes += row.Bytes;
            files += row.Files;
        }

        TotalText.Text = selected == 0
            ? "Nenhuma categoria selecionada"
            : $"Selecionado: {Optimizer.FormatBytes(bytes)} · {files:N0} arquivo(s) em {selected} categoria(s)";

        var hints = new List<string>();

        var admin = _rows.Count(r => r.IsAdminBlocked);
        if (admin > 0) hints.Add($"{admin} categoria(s) do sistema precisam de administrador");

        var open = _rows.Count(r => r.Blocked);
        if (open > 0) hints.Add($"{open} programa(s) aberto(s) — feche para incluir o cache");

        if (_rows.Any(r => !r.Scanned)) hints.Add("calculando tamanhos…");

        if (hints.Count == 0) hints.Add("Caches são recriados quando você usa os programas.");

        HintText.Text = string.Join(" · ", hints);
        AdminBtn.Visibility = admin > 0 ? Visibility.Visible : Visibility.Collapsed;
        CleanBtn.IsEnabled = !_busy && selected > 0;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
    }

    private static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
