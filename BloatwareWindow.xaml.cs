using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Interop;
using PcGuardian.Core;

namespace PcGuardian;

public partial class BloatwareWindow : Window
{
    private readonly ObservableCollection<BloatRow> _rows = new();
    private bool _busy;
    private bool _closed;

    public BloatwareWindow()
    {
        InitializeComponent();
        if (App.AppIcon is not null) { Icon = App.AppIcon; HeaderIcon.Source = App.AppIcon; }
        Items.ItemsSource = _rows;
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _closed = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeMethods.UseDarkTitleBar(new WindowInteropHelper(this).Handle);
    }

    private async Task LoadAsync()
    {
        if (_busy) return;
        _busy = true;
        SetBusy(true, "Listando apps instalados…");
        _rows.Clear();
        try
        {
            var list = await Task.Run(() => BloatwareManager.ListAsync(CancellationToken.None));
            if (_closed) return;
            foreach (var app in list) _rows.Add(new BloatRow(app) { IsSelected = app.Recommended });
            SummaryText.Text = _rows.Count == 0
                ? "Nenhum app removível encontrado (ou não foi possível listar)."
                : $"{_rows.Count} app(s) listados · {_rows.Count(r => r.App.Recommended)} recomendado(s) para remoção.";
            StatusText.Text = "";
        }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = "Falha ao listar: " + ex.Message;
        }
        finally { _busy = false; SetBusy(false, ""); }
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        var selected = _rows.Where(r => r.IsSelected).Select(r => r.App).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show(this, "Selecione ao menos um app para remover.", "Bloatware", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var msg = $"Remover {selected.Count} app(s)?\n\n" + string.Join("\n", selected.Take(12).Select(a => "• " + a.Display)) + (selected.Count > 12 ? $"\n… e mais {selected.Count - 12}" : "");
        if (RestoreChk.IsChecked == true)
            msg += "\n\nUm ponto de restauração será criado antes (pode levar alguns minutos).";
        else
            msg += "\n\nATENÇÃO: você desmarcou o ponto de restauração.";

        var answer = MessageBox.Show(this, msg, "Confirmar remoção", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;

        _busy = true;
        SetBusy(true, "Preparando…");
        try
        {
            if (RestoreChk.IsChecked == true)
            {
                StatusText.Text = "Criando ponto de restauração (pode demorar)…";
                var (ok, rmsg) = await Task.Run(() => BloatwareManager.CreateRestorePointAsync("PcGuardian antes de remover bloatware", CancellationToken.None));
                if (!ok)
                {
                    var cont = MessageBox.Show(this, rmsg + "\n\nDeseja continuar SEM ponto de restauração?", "Ponto de restauração", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                    if (cont != MessageBoxResult.Yes) { StatusText.Text = rmsg; return; }
                }
                else
                {
                    StatusText.Text = rmsg;
                }
            }

            StatusText.Text = "Removendo apps…";
            var removeProv = ProvisionedChk.IsChecked == true;
            var (removed, failed) = await Task.Run(() => BloatwareManager.RemoveAsync(selected, removeProv, CancellationToken.None));

            var summary = $"Removidos: {removed}.";
            if (failed.Count > 0) summary += $" Falhas: {failed.Count}.";
            StatusText.Text = summary;
            SummaryText.Text = summary + (failed.Count > 0 ? " (alguns exigem administrador ou não podem ser removidos)" : "");

            if (failed.Count > 0)
            {
                MessageBox.Show(this, summary + "\n\n" + string.Join("\n", failed.Take(10)), "Resultado", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Erro: " + ex.Message;
        }
        finally { _busy = false; SetBusy(false, ""); }
    }

    private void SetBusy(bool busy, string status)
    {
        RefreshBtn.IsEnabled = !busy;
        RemoveBtn.IsEnabled = !busy;
        SelectRecBtn.IsEnabled = !busy;
        if (!string.IsNullOrEmpty(status)) StatusText.Text = status;
        System.Windows.Input.Mouse.OverrideCursor = busy ? System.Windows.Input.Cursors.Wait : null;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();
    private void SelectRecommended_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsSelected = r.App.Recommended;
        Items.Items.Refresh();
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

public sealed class BloatRow
{
    public BloatRow(AppxBloat app) { App = app; IsSelected = app.Recommended; }
    public AppxBloat App { get; }
    public string Display => App.Display;
    public string Name => App.Name;
    public string Note => App.Note + (App.NonRemovable ? " · marcado como não removível pelo sistema" : "");
    public string Status => App.Status;
    public bool IsSelected { get; set; }
}
