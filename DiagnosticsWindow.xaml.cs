using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PcGuardian.Core;

namespace PcGuardian;

public partial class DiagnosticsWindow : Window
{
    private readonly AppConfig _config;
    private readonly MonitorEngine? _engine;
    private readonly ObservableCollection<FindingRow> _rows = new();

    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _closed;

    /// <summary>Definido quando o usuário pede para ver o problema no painel principal.</summary>
    public bool OpenPanelRequested { get; private set; }

    public DiagnosticsWindow(AppConfig config, MonitorEngine? engine)
    {
        InitializeComponent();

        _config = config;
        _engine = engine;

        if (App.AppIcon is not null)
        {
            Icon = App.AppIcon;
            HeaderIcon.Source = App.AppIcon;
        }

        Findings.ItemsSource = _rows;

        Loaded += (_, _) => _ = ScanAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            CancelScan();
        };
    }

    // ---------------------------------------------------------------- verificação

    private async Task ScanAsync()
    {
        if (_busy) return;

        try { _cts?.Cancel(); } catch { }
        var cts = new CancellationTokenSource();
        _cts = cts;
        var token = cts.Token;

        _busy = true;
        SetBusy(true);
        _rows.Clear();
        VerdictText.Text = "Verificando o computador…";
        VerdictText.Foreground = MutedBrush;
        CountsText.Text = "";
        StatusText.Text = "Iniciando verificação…";

        var progress = new Progress<string>(message =>
        {
            if (!token.IsCancellationRequested && !_closed) StatusText.Text = message;
        });

        try
        {
            var report = await Task.Run(() => SlownessScanner.ScanAsync(_config, progress, token), token);

            if (_closed || token.IsCancellationRequested) return;

            foreach (var finding in report.Findings)
                _rows.Add(new FindingRow(finding, _engine is not null));

            VerdictText.Text = report.Verdict;
            VerdictText.Foreground = report.CriticalCount > 0
                ? CriticalBrush
                : report.WarningCount > 0 ? WarningBrush : OkBrush;

            CountsText.Text = $"{report.CriticalCount} crítico(s) · {report.WarningCount} ponto(s) de atenção · " +
                              $"{report.OkCount} OK/observação(ões)";
            StatusText.Text = $"Verificação concluída às {DateTime.Now:HH:mm} — somente leitura, nada foi alterado.";
        }
        catch (OperationCanceledException)
        {
            if (!_closed) StatusText.Text = "Verificação cancelada.";
        }
        catch (Exception ex)
        {
            if (_closed) return;
            VerdictText.Text = "Não foi possível concluir a verificação";
            VerdictText.Foreground = CriticalBrush;
            StatusText.Text = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
            cts.Dispose();
            _busy = false;
            if (!_closed) SetBusy(false);
        }
    }

    private void CancelScan()
    {
        try { _cts?.Cancel(); } catch { }
    }

    private void SetBusy(bool busy)
    {
        ScanBtn.Content = busy ? "Verificando…" : "Verificar novamente";
        ScanBtn.IsEnabled = !busy;
    }

    // ---------------------------------------------------------------- ações

    private void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy) _ = ScanAsync();
    }

    private void Action_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FindingRow row) return;

        switch (row.ActionId)
        {
            case "startup":
                new StartupWindow { Owner = this }.ShowDialog();
                _ = ScanAsync();
                break;

            case "cleanup":
                if (_engine is null)
                {
                    MessageBox.Show(this,
                        "A limpeza profunda precisa do motor de monitoramento e não está disponível neste contexto.",
                        "Limpeza profunda", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                new DeepCleanWindow(_config, _engine) { Owner = this }.ShowDialog();
                _ = ScanAsync();
                break;

            case "panel":
                OpenPanelRequested = true;
                Close();
                break;
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
    }

    // ---------------------------------------------------------------- cores

    private static readonly Brush MutedBrush = Freeze(0x94, 0xA3, 0xB8);
    private static readonly Brush CriticalBrush = Freeze(0xF8, 0x71, 0x71);
    private static readonly Brush WarningBrush = Freeze(0xFB, 0xBF, 0x24);
    private static readonly Brush InfoBrush = Freeze(0x38, 0xBD, 0xF8);
    private static readonly Brush OkBrush = Freeze(0x4A, 0xDE, 0x80);

    internal static Brush BrushFor(FindingSeverity severity) => severity switch
    {
        FindingSeverity.Critical => CriticalBrush,
        FindingSeverity.Warning => WarningBrush,
        FindingSeverity.Info => InfoBrush,
        _ => OkBrush
    };

    private static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Linha da verificação de lentidão.</summary>
public sealed class FindingRow
{
    public FindingRow(DiagnosticFinding finding, bool canOpenCleanup = true)
    {
        Finding = finding;
        _canOpenCleanup = canOpenCleanup;
    }

    public DiagnosticFinding Finding { get; }

    public string Title => Finding.Title;
    public string Category => Finding.Category;
    public string Detail => Finding.Detail;
    public string Advice => Finding.Advice;
    public string ActionText => Finding.ActionText ?? "";
    public string ActionId => Finding.ActionId ?? "";

    public Visibility AdviceVisibility =>
        string.IsNullOrWhiteSpace(Finding.Advice) ? Visibility.Collapsed : Visibility.Visible;

    public Visibility ActionVisibility
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Finding.ActionText)) return Visibility.Collapsed;
            if (Finding.ActionId == "cleanup" && !_canOpenCleanup) return Visibility.Collapsed;
            return Visibility.Visible;
        }
    }

    private readonly bool _canOpenCleanup;

    public string BadgeText => Finding.Severity switch
    {
        FindingSeverity.Critical => "CRÍTICO",
        FindingSeverity.Warning => "ATENÇÃO",
        FindingSeverity.Info => "INFO",
        _ => "OK"
    };

    public Brush BadgeBrush => DiagnosticsWindow.BrushFor(Finding.Severity);
    public Brush BarBrush => BadgeBrush;
}
