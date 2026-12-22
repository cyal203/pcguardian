using System.Drawing;
using WinForms = System.Windows.Forms;

namespace PcGuardian.Ui;

/// <summary>Ícone da bandeja com menu de contexto e notificações.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _notify;
    private readonly Icon _icon;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private readonly WinForms.ToolStripMenuItem _widgetItem;

    public System.Windows.Media.ImageSource WindowIcon { get; }

    public TrayIcon(Action open, Action optimize, Action deepClean, Action startup,
        Action diagnostics, Action largeFiles, Action bloatware, Action flushDns, Action toggleWidget,
        Action toggleAutomation, Action settings, Action exit, Action notes, Action versions)
    {
        _icon = AppIcons.LoadTrayIcon();
        WindowIcon = AppIcons.LoadWindowIcon();

        var menu = new WinForms.ContextMenuStrip
        {
            BackColor = System.Drawing.Color.FromArgb(17, 24, 39),
            ForeColor = System.Drawing.Color.FromArgb(229, 231, 235),
            Renderer = new WinForms.ToolStripProfessionalRenderer(new DarkColors()),
            ShowImageMargin = false
        };

        menu.Items.Add(new WinForms.ToolStripMenuItem("Abrir painel", null, (_, _) => open()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Otimizar agora", null, (_, _) => optimize()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Limpeza profunda...", null, (_, _) => deepClean()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Inicialização do Windows...", null, (_, _) => startup()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Verificar lentidão...", null, (_, _) => diagnostics()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Arquivos grandes...", null, (_, _) => largeFiles()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Apps pré-instalados (bloatware)...", null, (_, _) => bloatware()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Limpar cache DNS", null, (_, _) => flushDns()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Novidades da versão...", null, (_, _) => notes()));
        menu.Items.Add(new WinForms.ToolStripMenuItem("Versões e backup...", null, (_, _) => versions()));

        _widgetItem = new WinForms.ToolStripMenuItem("Ocultar widget", null, (_, _) => toggleWidget());
        menu.Items.Add(_widgetItem);

        _pauseItem = new WinForms.ToolStripMenuItem("Pausar automação", null, (_, _) => toggleAutomation());
        menu.Items.Add(_pauseItem);

        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(new WinForms.ToolStripMenuItem("Configurações", null, (_, _) => settings()));
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(new WinForms.ToolStripMenuItem("Sair", null, (_, _) => exit()));

        _notify = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "Guardião de Recursos",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notify.DoubleClick += (_, _) => open();
    }

    public void UpdateAutomationState(bool enabled) =>
        _pauseItem.Text = enabled ? "Pausar automação" : "Retomar automação";

    public void UpdateWidgetState(bool visible) =>
        _widgetItem.Text = visible ? "Ocultar widget" : "Mostrar widget";

    public void ShowBalloon(string title, string text, WinForms.ToolTipIcon icon = WinForms.ToolTipIcon.Info)
    {
        try
        {
            // Balões da bandeja têm limites de tamanho; truncar evita ArgumentException.
            var safeTitle = title.Length > 62 ? title[..59] + "..." : title;
            var safeText = text.Length > 250 ? text[..247] + "..." : text;

            _notify.ShowBalloonTip(5000, safeTitle, safeText, icon);
        }
        catch
        {
            // notificações podem estar desativadas no Windows
        }
    }

    public void Dispose()
    {
        try
        {
            _notify.Visible = false;
            _notify.Dispose();
        }
        catch
        {
            // encerrando
        }

        _icon.Dispose();
    }

    private sealed class DarkColors : WinForms.ProfessionalColorTable
    {
        public override System.Drawing.Color MenuItemSelected =>
            System.Drawing.Color.FromArgb(30, 41, 59);

        public override System.Drawing.Color MenuItemBorder =>
            System.Drawing.Color.FromArgb(30, 41, 59);

        public override System.Drawing.Color MenuBorder =>
            System.Drawing.Color.FromArgb(51, 65, 85);

        public override System.Drawing.Color SeparatorDark =>
            System.Drawing.Color.FromArgb(51, 65, 85);

        public override System.Drawing.Color SeparatorLight =>
            System.Drawing.Color.FromArgb(51, 65, 85);

        public override System.Drawing.Color ToolStripDropDownBackground =>
            System.Drawing.Color.FromArgb(17, 24, 39);
    }
}
