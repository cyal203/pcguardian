using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PcGuardian.Core;

namespace PcGuardian;

public partial class StartupWindow : Window
{
    private readonly ObservableCollection<StartupRow> _rows = new();

    public StartupWindow()
    {
        InitializeComponent();

        if (App.AppIcon is not null)
        {
            Icon = App.AppIcon;
            HeaderIcon.Source = App.AppIcon;
        }

        Items.ItemsSource = _rows;
        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        _rows.Clear();

        foreach (var entry in StartupManager.Read())
            _rows.Add(new StartupRow(entry));

        var active = _rows.Count(r => r.RowEnabled && !r.Entry.Managed);
        var disabled = _rows.Count(r => !r.RowEnabled);
        var admin = _rows.Count(r => r.Entry.RequiresAdmin);
        var managed = _rows.Count(r => r.Entry.Managed);
        var heavy = _rows.Count(r => r.RowEnabled && r.Impact.Level == StartupImpactLevel.Heavy);
        var broken = _rows.Count(r => r.RowEnabled && r.Impact.Level == StartupImpactLevel.Broken);

        var parts = new List<string>
        {
            $"{active} ativo(s)",
            $"{disabled} desativado(s)"
        };

        if (heavy > 0) parts.Add($"{heavy} pesado(s)");
        if (broken > 0) parts.Add($"{broken} quebrado(s)");
        if (managed > 0) parts.Add($"{managed} gerenciado(s) pelo Guardião");
        if (admin > 0) parts.Add($"{admin} de todos os usuários");
        if (_rows.Count == 0) parts = new List<string> { "Nenhum programa de inicialização encontrado." };

        SummaryText.Text = string.Join(" · ", parts);
    }

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not StartupRow row) return;

        if (!row.Entry.CanToggle) return;

        var target = !row.RowEnabled;

        if (!StartupManager.SetEnabled(row.Entry, target, out var error))
        {
            MessageBox.Show(this, error, "Inicialização do Windows",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Reload();
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => Reload();

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            Directory.CreateDirectory(folder);

            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Não foi possível abrir a pasta:\n" + ex.Message,
                "Inicialização do Windows", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
    }
}

/// <summary>Linha da tela de inicialização.</summary>
public sealed class StartupRow
{
    private static readonly Brush ActiveBrush = Freeze(0x86, 0xEF, 0xAC);
    private static readonly Brush DisabledBrush = Freeze(0x94, 0xA3, 0xB8);
    private static readonly Brush AdminBrush = Freeze(0xFB, 0x92, 0x3C);
    private static readonly Brush ManagedBrush = Freeze(0x38, 0xBD, 0xF8);
    private static readonly Brush HeavyBrush = Freeze(0xFB, 0x92, 0x3C);
    private static readonly Brush BrokenBrush = Freeze(0xF8, 0x71, 0x71);
    private static readonly Brush KeepBrush = Freeze(0x38, 0xBD, 0xF8);
    private static readonly Brush UpdaterBrush = Freeze(0xA7, 0x8B, 0xFA);
    private static readonly Brush NormalBrush = Freeze(0x4A, 0xDE, 0x80);

    public StartupRow(StartupEntry entry)
    {
        Entry = entry;
        Impact = StartupAnalyzer.Analyze(entry);
    }

    public StartupEntry Entry { get; }
    public StartupImpact Impact { get; }

    public bool RowEnabled => Entry.Enabled;

    public string Name => Entry.Name;
    public string CommandText => Entry.CommandText;
    public string SourceText => Entry.SourceText;

    public string StatusText => Entry.Managed
        ? "gerenciado pelo app"
        : Entry.RequiresAdmin
            ? "requer administrador"
            : Entry.Enabled
                ? "ativo"
                : "desativado";

    public Brush StatusBrush => Entry.Managed
        ? ManagedBrush
        : Entry.RequiresAdmin
            ? AdminBrush
            : Entry.Enabled
                ? ActiveBrush
                : DisabledBrush;

    public Visibility ToggleVisibility =>
        Entry.CanToggle ? Visibility.Visible : Visibility.Collapsed;

    public string ToggleText => Entry.ToggleText;

    public string ToggleHint => Entry.Managed
        ? "Controlado em Configurações → Iniciar com o Windows"
        : Entry.RequiresAdmin
            ? "Abra o Guardião como administrador para alterar"
            : Entry.Enabled
                ? "Impede de abrir junto com o Windows"
                : "Volta a abrir junto com o Windows";

    public double RowOpacity => Entry.Enabled ? 1.0 : 0.6;

    // ---- análise de impacto (somente leitura) ----

    public Visibility ImpactVisibility => RowEnabled ? Visibility.Visible : Visibility.Collapsed;
    public string ImpactText => Impact.Badge;

    public Brush ImpactBrush => Impact.Level switch
    {
        StartupImpactLevel.Heavy => HeavyBrush,
        StartupImpactLevel.Broken => BrokenBrush,
        StartupImpactLevel.Keep => KeepBrush,
        StartupImpactLevel.Updater => UpdaterBrush,
        StartupImpactLevel.Managed => ManagedBrush,
        _ => NormalBrush
    };

    public string TargetText => RowEnabled ? Impact.TargetText : "";
    public Visibility TargetVisibility =>
        string.IsNullOrWhiteSpace(TargetText) ? Visibility.Collapsed : Visibility.Visible;

    public string ReasonText => RowEnabled ? Impact.Reason : "";
    public Visibility ReasonVisibility =>
        string.IsNullOrWhiteSpace(ReasonText) ? Visibility.Collapsed : Visibility.Visible;

    private static Brush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
