using System.Diagnostics;
using System.Windows;
using PcGuardian.Core;
using PcGuardian.Ui;

namespace PcGuardian;

/// <summary>
/// Mostra as notas da versão instalada — as mesmas publicadas na release do GitHub.
/// Abre sozinha logo depois de uma atualização e pode ser reaberta pela bandeja,
/// pelas configurações ou pelo atalho <c>--notes</c>.
/// </summary>
public partial class NotesWindow : Window
{
    private readonly bool _auto;
    private ReleaseNotes? _notes;

    /// <param name="auto">Quando verdadeiro, marca as notas como já exibidas ao fechar.</param>
    public NotesWindow(bool auto = false)
    {
        InitializeComponent();

        _auto = auto;

        if (App.AppIcon is not null)
        {
            Icon = App.AppIcon;
            HeaderIcon.Source = App.AppIcon;
        }

        VersionText.Text = "v" + Updater.CurrentVersion;
        GitHubBtn.Visibility = Visibility.Collapsed;

        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) =>
        {
            if (_auto) ReleaseNotesStore.MarkAutoShown(Updater.CurrentVersion);
        };
    }

    private async Task LoadAsync()
    {
        LoadingText.Visibility = Visibility.Visible;

        try
        {
            _notes = await ReleaseNotesStore.EnsureAsync(Updater.CurrentVersion);
        }
        catch
        {
            _notes = ReleaseNotesStore.Load();
        }

        LoadingText.Visibility = Visibility.Collapsed;

        if (_notes is null || string.IsNullOrWhiteSpace(_notes.Body))
        {
            SubtitleText.Text = "Nenhuma nota encontrada";

            MarkdownView.Fill(NotesHost,
                $"Não encontrei notas publicadas para a versão v{Updater.CurrentVersion} por aqui.\n\n" +
                "Isso acontece quando o app foi instalado manualmente ou quando a versão ainda não tem uma release.\n\n" +
                "Use **Abrir no GitHub** para ver todas as versões publicadas.", OpenUrl);

            Footnote.Text = "Sem notas salvas neste computador.";
            GitHubBtn.Visibility = Visibility.Visible;
            return;
        }

        if (!string.IsNullOrWhiteSpace(_notes.Title))
            SubtitleText.Text = _notes.Title;

        MarkdownView.Fill(NotesHost, _notes.Body, OpenUrl);

        if (!string.IsNullOrWhiteSpace(_notes.Url))
            GitHubBtn.Visibility = Visibility.Visible;

        Footnote.Text = $"Notas salvas em {_notes.SavedUtc.ToLocalTime():dd/MM/yyyy} · " +
                        "a partir da release publicada no GitHub.";
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        var url = string.IsNullOrWhiteSpace(_notes?.Url)
            ? $"https://github.com/{UpdateService.Repository}/releases"
            : _notes!.Url;

        OpenUrl(url);
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // navegador indisponível
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
