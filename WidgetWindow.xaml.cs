using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PcGuardian.Core;

namespace PcGuardian;

/// <summary>
/// Widget flutuante com os três medidores. Pode ficar expandido (medidores grandes)
/// ou recolhido num canto (só os indicadores), ser arrastado com o mouse, ficar sobre
/// as outras janelas (opcional) e ter transparência ajustável pelo controle na base
/// ou com Ctrl + roda do mouse. Modo, posição e transparência ficam salvos.
/// </summary>
public partial class WidgetWindow : Window
{
    private const double EdgeMargin = 24;
    private const double DragThreshold = 3;
    private const double ExpandedWidth = 372;
    private const double CollapsedWidth = 214;
    private const double ExpandedHeightFallback = 250;
    private const double CollapsedHeightFallback = 48;

    private static readonly Brush CpuBrush = Frozen(Color.FromRgb(0xFB, 0x92, 0x3C));
    private static readonly Brush RamBrush = Frozen(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly Brush DiskBrush = Frozen(Color.FromRgb(0xA7, 0x8B, 0xFA));
    private static readonly Brush WarningBrush = Frozen(Color.FromRgb(0xEF, 0x44, 0x44));

    private readonly AppConfig _config;
    private readonly MonitorEngine _engine;
    private readonly Action _openPanel;
    private readonly Action _hideRequested;

    private bool _applying;
    private bool _modeBusy;
    private bool _dragging;

    private DateTime _lastExpandUtc = DateTime.MinValue;
    private DispatcherTimer? _dockTimer;

    private Point _dragStart;      // tela, em DIPs
    private Point _windowStart;

    public WidgetWindow(AppConfig config, MonitorEngine engine, Action openPanel, Action hideRequested)
    {
        InitializeComponent();

        _config = config;
        _engine = engine;
        _openPanel = openPanel;
        _hideRequested = hideRequested;

        if (App.AppIcon is not null) Icon = App.AppIcon;

        PinButton.Checked += (_, _) => SetTopmost(true, persist: true);
        PinButton.Unchecked += (_, _) => SetTopmost(false, persist: true);

        SetTopmost(config.Widget.AlwaysOnTop, persist: false);

        var percent = Math.Clamp(config.Widget.Opacity, 0.2, 1.0) * 100;
        _applying = true;
        OpacitySlider.Value = percent;
        _applying = false;
        ApplyOpacity(percent, persist: false);

        RefreshThresholds();
        ApplyModeVisuals(config.Widget.Collapsed);

        _engine.SampleReady += OnSample;
        Loaded += OnLoaded;
        Closed += OnClosed;
        MouseEnter += (_, _) => CancelAutoDock();
        MouseLeave += (_, _) => ScheduleAutoDock();
    }

    // ---------------------------------------------------------------- ciclo de vida

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Primeira vez recolhido: se ainda não há posição própria, usa a posição
        // salva do modo expandido para escolher o monitor e o canto mais próximos.
        if (_config.Widget.Collapsed &&
            _config.Widget.CollapsedLeft is null && _config.Widget.CollapsedTop is null &&
            _config.Widget.Left is { } left && _config.Widget.Top is { } top)
        {
            Left = left;
            Top = top;
        }

        PlaceForMode(_config.Widget.Collapsed, restoreSaved: true,
            snapToCorner: _config.Widget.Collapsed, persist: false);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _engine.SampleReady -= OnSample;
        if (_dockTimer is not null)
        {
            _dockTimer.Stop();
            _dockTimer.Tick -= DockTimer_Tick;
            _dockTimer = null;
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // Janela "ferramenta": não aparece no Alt+Tab nem na barra de tarefas.
        NativeMethods.MakeToolWindow(new WindowInteropHelper(this).Handle);
    }

    // ---------------------------------------------------------------- métricas

    private void OnSample(SystemSnapshot snapshot)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;

        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => ApplySample(snapshot)));
            return;
        }

        ApplySample(snapshot);
    }

    private void ApplySample(SystemSnapshot snapshot)
    {
        CpuGauge.Value = snapshot.CpuPercent;
        RamGauge.Value = snapshot.RamPercent;
        DiskGauge.Value = snapshot.DiskUsedPercent;

        CpuMini.Text = $"{snapshot.CpuPercent:0}%";
        RamMini.Text = $"{snapshot.RamPercent:0}%";
        DiskMini.Text = $"{snapshot.DiskUsedPercent:0}%";

        CpuMini.Foreground = snapshot.CpuPercent >= _config.Cpu.Threshold ? WarningBrush : CpuBrush;
        RamMini.Foreground = snapshot.RamPercent >= _config.Ram.Threshold ? WarningBrush : RamBrush;
        DiskMini.Foreground = snapshot.DiskUsedPercent >= _config.Disk.Threshold ? WarningBrush : DiskBrush;

        CpuGauge.ToolTip = $"CPU {snapshot.CpuPercent:0}% · {snapshot.CpuCores} núcleos · " +
                           $"limite {_config.Cpu.Threshold:0}%";
        RamGauge.ToolTip = $"RAM {snapshot.RamUsedMb / 1024:F1} / {snapshot.RamTotalMb / 1024:F1} GB " +
                           $"({snapshot.RamPercent:0}%) · limite {_config.Ram.Threshold:0}%";
        DiskGauge.ToolTip = $"Disco {snapshot.DiskFreeGb:F1} GB livres " +
                            $"({snapshot.DiskUsedPercent:0}% usado) · limite {_config.Disk.Threshold:0}%";

        CpuMini.ToolTip = CpuGauge.ToolTip;
        RamMini.ToolTip = RamGauge.ToolTip;
        DiskMini.ToolTip = DiskGauge.ToolTip;
    }

    /// <summary>Aplica limites e modo (expandido/recolhido) alterados nas configurações.</summary>
    public void ApplyConfig()
    {
        RefreshThresholds();
        SetTopmost(_config.Widget.AlwaysOnTop, persist: false);
        ApplyOpacity(Math.Clamp(_config.Widget.Opacity, 0.2, 1.0) * 100, persist: false);
        ApplyMode();
    }

    private void RefreshThresholds()
    {
        CpuGauge.Threshold = _config.Cpu.Threshold;
        RamGauge.Threshold = _config.Ram.Threshold;
        DiskGauge.Threshold = _config.Disk.Threshold;
    }

    // ---------------------------------------------------------------- modo recolhido

    private void ApplyMode()
    {
        var collapsed = _config.Widget.Collapsed;
        var showingCollapsed = CollapsedShell.Visibility == Visibility.Visible;
        if (showingCollapsed == collapsed) return;

        SetCollapsed(collapsed, persist: false);
    }

    private void ApplyModeVisuals(bool collapsed)
    {
        CollapsedShell.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        ExpandedShell.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        Width = collapsed ? CollapsedWidth : ExpandedWidth;
    }

    private void SetCollapsed(bool collapsed, bool persist)
    {
        if (_modeBusy) return;

        _modeBusy = true;
        try
        {
            CancelAutoDock();

            // Guarda a posição do modo que está saindo antes de trocar o tamanho.
            if (IsLoaded) StoreCurrentPosition();

            _config.Widget.Collapsed = collapsed;
            ApplyModeVisuals(collapsed);
            if (!collapsed) _lastExpandUtc = DateTime.UtcNow;

            if (IsLoaded)
            {
                UpdateLayout();
                PlaceForMode(collapsed, restoreSaved: !collapsed,
                    snapToCorner: collapsed, persist: persist);
            }

            if (persist) ConfigStore.Save(_config);
        }
        finally
        {
            _modeBusy = false;
        }
    }

    private void ScheduleAutoDock()
    {
        if (!_config.Widget.AutoDock || _config.Widget.Collapsed || _dragging || _modeBusy) return;
        if ((DateTime.UtcNow - _lastExpandUtc).TotalMilliseconds < 600) return;
        if (IsMouseOver) return;

        _dockTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _dockTimer.Stop();
        _dockTimer.Tick -= DockTimer_Tick;
        _dockTimer.Tick += DockTimer_Tick;
        _dockTimer.Start();
    }

    private void CancelAutoDock()
    {
        _dockTimer?.Stop();
    }

    private void DockTimer_Tick(object? sender, EventArgs e)
    {
        CancelAutoDock();
        if (!_config.Widget.AutoDock || _config.Widget.Collapsed || _dragging || _modeBusy) return;
        if (IsMouseOver) return;
        SetCollapsed(true, persist: true);
    }

    private void Collapse_Click(object sender, RoutedEventArgs e) => SetCollapsed(true, persist: true);

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        SetCollapsed(false, persist: true);
        ScheduleAutoDock();
    }

    // ---------------------------------------------------------------- transparência

    private void OpacitySlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Durante o InitializeComponent o handler já existe, mas a configuração ainda não.
        if (_applying || _config is null || OpacityLabel is null) return;
        ApplyOpacity(e.NewValue, persist: true);
    }

    private void ApplyOpacity(double percent, bool persist)
    {
        var value = Math.Clamp(percent, 20, 100);

        Opacity = value / 100.0;
        OpacityLabel.Text = $"{value:0}%";
        _config.Widget.Opacity = Opacity;

        if (Math.Abs(OpacitySlider.Value - value) > 0.01)
        {
            _applying = true;
            OpacitySlider.Value = value;
            _applying = false;
        }

        if (persist) ConfigStore.Save(_config);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            base.OnMouseWheel(e);
            return;
        }

        ApplyOpacity(Opacity * 100 + (e.Delta > 0 ? 5 : -5), persist: true);
        e.Handled = true;
    }

    // ---------------------------------------------------------------- sempre visível

    private void SetTopmost(bool on, bool persist)
    {
        if (_applying) return;

        _applying = true;
        Topmost = on;
        PinButton.IsChecked = on;
        PinButton.Content = on ? "fixado" : "fixar";
        PinButton.ToolTip = on
            ? "Fixado sobre as outras janelas — clique para desfixar"
            : "Mantém o widget sobre as outras janelas";
        _config.Widget.AlwaysOnTop = on;
        _applying = false;

        if (persist) ConfigStore.Save(_config);
    }

    // ---------------------------------------------------------------- arrastar / clicar

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        if (IsInteractive(e.OriginalSource as DependencyObject)) return;

        if (e.ClickCount == 2 && !_config.Widget.Collapsed &&
            (DateTime.UtcNow - _lastExpandUtc).TotalMilliseconds > 500)
        {
            _openPanel();
            return;
        }

        _dragStart = ScreenPoint(e);
        _windowStart = new Point(Left, Top);
        _dragging = false;

        try { CaptureMouse(); } catch { }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;

        var current = ScreenPoint(e);
        var dx = current.X - _dragStart.X;
        var dy = current.Y - _dragStart.Y;

        if (!_dragging && Math.Abs(dx) + Math.Abs(dy) < DragThreshold) return;

        _dragging = true;
        Left = _windowStart.X + dx;
        Top = _windowStart.Y + dy;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        // Botões (recolher, fixar, fechar, expandir) já trataram o clique.
        if (e.Handled) return;

        if (IsMouseCaptured) ReleaseMouseCapture();

        if (_dragging)
        {
            _dragging = false;
            StoreCurrentPosition();
            ConfigStore.Save(_config);
            return;
        }

        // Clique simples no modo recolhido expande o widget.
        if (_config.Widget.Collapsed)
        {
            SetCollapsed(false, persist: true);
            ScheduleAutoDock();
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => _hideRequested();

    /// <summary>Evita iniciar arrasto ao usar o deslizante ou os botões do cabeçalho.</summary>
    private static bool IsInteractive(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or Slider) return true;
            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    private Point ScreenPoint(MouseEventArgs e)
    {
        var point = PointToScreen(e.GetPosition(this));
        var dpi = VisualTreeHelper.GetDpi(this);
        return new Point(point.X / dpi.DpiScaleX, point.Y / dpi.DpiScaleY);
    }

    // ---------------------------------------------------------------- posição

    private void StoreCurrentPosition()
    {
        if (double.IsNaN(Left) || double.IsNaN(Top)) return;

        if (_config.Widget.Collapsed)
        {
            _config.Widget.CollapsedLeft = Left;
            _config.Widget.CollapsedTop = Top;
        }
        else
        {
            _config.Widget.Left = Left;
            _config.Widget.Top = Top;
        }
    }

    private void PlaceForMode(bool collapsed, bool restoreSaved, bool snapToCorner, bool persist)
    {
        var width = collapsed ? CollapsedWidth : ExpandedWidth;
        var height = ActualHeight > 0
            ? ActualHeight
            : collapsed ? CollapsedHeightFallback : ExpandedHeightFallback;

        var savedLeft = collapsed ? _config.Widget.CollapsedLeft : _config.Widget.Left;
        var savedTop = collapsed ? _config.Widget.CollapsedTop : _config.Widget.Top;
        var hasSaved = savedLeft is { } sl && savedTop is { } st && IsOnScreen(sl, st);
        var useSaved = restoreSaved && hasSaved;

        // Monitor de referência: onde o widget está agora (ou onde estava salvo).
        var refLeft = useSaved
            ? savedLeft!.Value
            : double.IsNaN(Left) ? SystemParameters.WorkArea.Right - width / 2 : Left;
        var refTop = useSaved
            ? savedTop!.Value
            : double.IsNaN(Top) ? SystemParameters.WorkArea.Bottom - height / 2 : Top;

        var area = WorkAreaFor(refLeft, refTop, width, height);

        double left;
        double top;

        if (useSaved)
        {
            left = savedLeft!.Value;
            top = savedTop!.Value;
        }
        else if (snapToCorner)
        {
            // Canto mais próximo, dentro do monitor onde o widget está.
            var centerX = double.IsNaN(Left) ? area.Left + area.Width / 2 : Left + ActualWidth / 2;
            var centerY = double.IsNaN(Top) ? area.Top + area.Height / 2 : Top + ActualHeight / 2;

            left = centerX > area.Left + area.Width / 2
                ? area.Right - width - EdgeMargin
                : area.Left + EdgeMargin;

            top = centerY > area.Top + area.Height / 2
                ? area.Bottom - height - EdgeMargin
                : area.Top + EdgeMargin;
        }
        else
        {
            left = area.Right - width - EdgeMargin;
            top = area.Bottom - height - EdgeMargin;
        }

        // Nunca deixa o widget sair da área de trabalho do monitor.
        var minLeft = area.Left + 2;
        var maxLeft = Math.Max(minLeft, area.Right - width - 2);
        var minTop = area.Top + 2;
        var maxTop = Math.Max(minTop, area.Bottom - height - 2);

        left = Math.Clamp(left, minLeft, maxLeft);
        top = Math.Clamp(top, minTop, maxTop);

        Left = left;
        Top = top;

        if (collapsed)
        {
            _config.Widget.CollapsedLeft = left;
            _config.Widget.CollapsedTop = top;
        }
        else
        {
            _config.Widget.Left = left;
            _config.Widget.Top = top;
        }

        if (persist) ConfigStore.Save(_config);
    }

    /// <summary>Área de trabalho (em DIPs) do monitor que contém o ponto indicado.</summary>
    private Rect WorkAreaFor(double left, double top, double width, double height)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var x = left + width / 2;
        var y = top + height / 2;

        if (double.IsNaN(x) || double.IsNaN(y))
        {
            var primary = SystemParameters.WorkArea;
            return new Rect(primary.Left, primary.Top, primary.Width, primary.Height);
        }

        var point = new System.Drawing.Point(
            (int)Math.Round(x * dpi.DpiScaleX),
            (int)Math.Round(y * dpi.DpiScaleY));

        var screen = System.Windows.Forms.Screen.FromPoint(point);
        var bounds = screen.WorkingArea;

        return new Rect(
            bounds.Left / dpi.DpiScaleX,
            bounds.Top / dpi.DpiScaleY,
            bounds.Width / dpi.DpiScaleX,
            bounds.Height / dpi.DpiScaleY);
    }

    private bool IsOnScreen(double left, double top)
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 190;

        var vx = SystemParameters.VirtualScreenLeft;
        var vy = SystemParameters.VirtualScreenTop;
        var vw = SystemParameters.VirtualScreenWidth;
        var vh = SystemParameters.VirtualScreenHeight;

        return left + width > vx + 60 &&
               left < vx + vw - 60 &&
               top + height > vy + 30 &&
               top < vy + vh - 30;
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
