using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using PcGuardian.Core;

namespace PcGuardian;

/// <summary>
/// Lista as cópias locais do executável e permite voltar a qualquer uma delas.
/// Restaurar guarda a versão atual, troca o executável, fixa a versão escolhida
/// e reinicia o app — assim uma atualização automática não desfaz a escolha.
/// </summary>
public partial class VersionsWindow : Window
{
    private readonly AppConfig _config;
    private readonly ObservableCollection<VersionRow> _rows = new();
    private bool _suppressPin;

    public VersionsWindow(AppConfig config)
    {
        InitializeComponent();

        _config = config;

        if (App.AppIcon is not null)
        {
            Icon = App.AppIcon;
            HeaderIcon.Source = App.AppIcon;
        }

        Items.ItemsSource = _rows;

        PinCheck.Checked += (_, _) => SetPin(pinned: true);
        PinCheck.Unchecked += (_, _) => SetPin(pinned: false);

        Loaded += (_, _) => Reload();
    }

    private void Reload()
    {
        _rows.Clear();

        var current = BackupStore.Normalize(Updater.CurrentVersion);
        foreach (var backup in BackupStore.List())
            _rows.Add(new VersionRow(backup, backup.Version == current));

        EmptyPanel.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CurrentText.Text = $"Versão em uso: v{current}";

        var pinned = _config.Updates.PinnedVersion;
        var isPinned = !string.IsNullOrWhiteSpace(pinned) &&
                       BackupStore.Normalize(pinned) == current;

        _suppressPin = true;
        PinCheck.IsChecked = isPinned;
        _suppressPin = false;

        PinHint.Text = isPinned
            ? "As verificações automáticas estão pausadas nesta versão. Use \"Verificar agora\" para atualizar sob demanda."
            : "Se você restaurar uma versão, ela é fixada automaticamente para não ser atualizada de volta.";
    }

    private void SetPin(bool pinned)
    {
        if (_suppressPin) return;

        _config.Updates.PinnedVersion = pinned ? Updater.CurrentVersion : null;
        ConfigStore.Save(_config);

        PinHint.Text = pinned
            ? "As verificações automáticas estão pausadas nesta versão. Use \"Verificar agora\" para atualizar sob demanda."
            : "Atualizações automáticas retomadas.";
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not VersionRow row) return;

        var answer = MessageBox.Show(this,
            $"Restaurar a v{row.Backup.Version}?\n\n" +
            "O Guardião vai reiniciar nesta versão e as atualizações automáticas ficarão " +
            "pausadas até você retomar. Sua configuração, histórico e limpezas não são alterados.",
            "Restaurar versão", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        // Guarda a versão em uso antes de trocar — restaurar também é reversível.
        BackupStore.SaveCurrent();

        _config.Updates.PinnedVersion = row.Backup.Version;
        ConfigStore.Save(_config);

        if (!Updater.TryApply(row.Backup.Path, App.ReleaseSingleInstanceForUpdate, out var error,
                arguments: "--tray --restored", deleteSource: false))
        {
            MessageBox.Show(this, "Não foi possível restaurar: " + error,
                "Versões e backup", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // O executável atual já foi renomeado; encerra este processo para o novo assumir.
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            await Task.Delay(900);

            if (Application.Current.MainWindow is MainWindow main)
                main.ExitForRestore();
            else
                Application.Current.Shutdown();
        }));
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(BackupStore.Folder);
            Process.Start(new ProcessStartInfo(BackupStore.Folder) { UseShellExecute = true });
        }
        catch
        {
            MessageBox.Show(this, "Não foi possível abrir a pasta de backups.",
                "Versões e backup", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(
                $"https://github.com/{UpdateService.Repository}/releases") { UseShellExecute = true });
        }
        catch
        {
            // navegador indisponível
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    /// <summary>Linha da lista de backups.</summary>
    public sealed class VersionRow
    {
        public VersionRow(BackupEntry backup, bool isCurrent)
        {
            Backup = backup;
            VersionLabel = "v" + backup.Version;
            DetailText = $"{backup.SavedAtUtc.ToLocalTime():dd/MM/yyyy HH:mm} · {backup.SizeText}" +
                         (isCurrent ? " · esta é a versão em uso" : "");
            CurrentVisibility = isCurrent ? Visibility.Visible : Visibility.Collapsed;
            CanRestore = !isCurrent;
        }

        public BackupEntry Backup { get; }
        public string VersionLabel { get; }
        public string DetailText { get; }
        public Visibility CurrentVisibility { get; }
        public bool CanRestore { get; }
    }
}
