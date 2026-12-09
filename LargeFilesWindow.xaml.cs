using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using PcGuardian.Core;
using WinForms = System.Windows.Forms;

namespace PcGuardian;

public partial class LargeFilesWindow : Window
{
    private readonly ObservableCollection<LargeFile> _files = new();

    private CancellationTokenSource? _cts;
    private bool _busy;
    private bool _closed;

    public LargeFilesWindow()
    {
        InitializeComponent();

        if (App.AppIcon is not null)
        {
            Icon = App.AppIcon;
            HeaderIcon.Source = App.AppIcon;
        }

        Items.ItemsSource = _files;
        FolderBox.Text = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        Loaded += (_, _) => _ = ScanAsync();
        Closed += (_, _) =>
        {
            _closed = true;
            CancelScan();
        };
    }

    // ---------------------------------------------------------------- análise

    private async Task ScanAsync()
    {
        if (_busy) return;

        var root = FolderBox.Text.Trim();
        if (!Directory.Exists(root))
        {
            SummaryText.Text = "Escolha uma pasta que exista para analisar.";
            return;
        }

        if (!int.TryParse(MinMbBox.Text.Trim(), out var mb) || mb < 1)
        {
            mb = 100;
            MinMbBox.Text = "100";
        }

        var minBytes = mb * 1024L * 1024L;

        CancelScan();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _busy = true;
        SetBusy(true);
        _files.Clear();
        SummaryText.Text = "";
        StatusText.Text = $"Procurando arquivos acima de {mb} MB…";

        var progress = new Progress<long>(count =>
        {
            if (!token.IsCancellationRequested)
                StatusText.Text = $"{count:N0} arquivos verificados…";
        });

        try
        {
            var found = await Task.Run(
                () => LargeFileScanner.Scan(root, minBytes, 150, token, progress), token);

            if (_closed || token.IsCancellationRequested) return;

            foreach (var file in found) _files.Add(file);

            var total = found.Sum(f => f.Bytes);

            SummaryText.Text = found.Count == 0
                ? $"Nenhum arquivo acima de {mb} MB em {root}."
                : $"{found.Count} arquivo(s) · {Optimizer.FormatBytes(total)} no total · " +
                  "os maiores aparecem primeiro";

            StatusText.Text = "Análise concluída.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Análise cancelada.";
        }
        catch (Exception ex)
        {
            StatusText.Text = "Falha na análise.";
            MessageBox.Show(this, "Não foi possível concluir a análise:\n" + ex.Message,
                "Arquivos grandes", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _busy = false;
            if (!_closed) SetBusy(false);
        }
    }

    private void CancelScan()
    {
        try { _cts?.Cancel(); } catch { }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    private void SetBusy(bool busy)
    {
        ScanBtn.Content = busy ? "Cancelar" : "Analisar";
        ScanBtn.IsEnabled = true;
        BrowseBtn.IsEnabled = !busy;
        FolderBox.IsEnabled = !busy;
        MinMbBox.IsEnabled = !busy;
    }

    // ---------------------------------------------------------------- ações

    private void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            CancelScan();
            return;
        }

        _ = ScanAsync();
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "Pasta para analisar",
            UseDescriptionForTitle = true,
            SelectedPath = FolderBox.Text
        };

        if (dialog.ShowDialog() != WinForms.DialogResult.OK) return;

        FolderBox.Text = dialog.SelectedPath;
        _ = ScanAsync();
    }

    private void OpenLocation_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LargeFile file) return;

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file.Path}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Não foi possível abrir a pasta:\n" + ex.Message,
                "Arquivos grandes", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Recycle_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LargeFile file) return;

        var answer = MessageBox.Show(this,
            $"Enviar para a lixeira?\n\n{file.Name}\n{file.SizeText}\n{file.Folder}\n\n" +
            "O arquivo pode ser restaurado pela lixeira do Windows.",
            "Arquivos grandes", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        if (!NativeMethods.TryRecycleFile(file.Path))
        {
            MessageBox.Show(this,
                "Não foi possível mover o arquivo. Ele pode estar em uso ou exigir permissão.",
                "Arquivos grandes", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _files.Remove(file);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_files.Count == 0)
        {
            SummaryText.Text = "Nenhum arquivo grande restante nesta lista.";
            return;
        }

        SummaryText.Text = $"{_files.Count} arquivo(s) · " +
                           $"{Optimizer.FormatBytes(_files.Sum(f => f.Bytes))} no total";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
    }
}
