using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using PcGuardian.Core;

namespace PcGuardian;

/// <summary>
/// Widget flutuante com os três medidores. Pode ser arrastado com o mouse, fica
/// sobre as outras janelas (opcional) e tem transparência ajustável pelo controle
/// na base ou com Ctrl + roda do mouse. Posição e transparência ficam salvas.
/// </summary>
public partial class WidgetWindow : Window
{
    private const double EdgeMargin = 24;
    private const double DragThreshold = 3;

    private readonly AppConfig _config;
    private readonly MonitorEngine _engine;
    private readonly Action _openPanel;
    private readonly Action _hideRequested;

    private bool _applying;
    private bool _dragging;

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
        RestorePosition();

        _engine.SampleReady += OnSample;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    // ---------------------------------------------------------------- ciclo de vida

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_config.Widget.Left is null || _config.Widget.Top is null)
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - EdgeMargin;
            Top = area.Bottom - ActualHeight - EdgeMargin;
        }
        else if (!IsOnScreen(Left, Top))
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - EdgeMargin;
            Top = area.Bottom - ActualHeight - EdgeMargin;
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _engine.SampleReady -= OnSample;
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

        RefreshThresholds();

        CpuGauge.ToolTip = $"CPU {snapshot.CpuPercent:0}% · {snapshot.CpuCores} núcleos · " +
                           $"limite {_config.Cpu.Threshold:0}%";
        RamGauge.ToolTip = $"RAM {snapshot.RamUsedMb / 1024:F1} / {snapshot.RamTotalMb / 1024:F1} GB " +
                           $"({snapshot.RamPercent:0}%) · limite {_config.Ram.Threshold:0}%";
        DiskGauge.ToolTip = $"Disco {snapshot.DiskFreeGb:F1} GB livres " +
                            $"({snapshot.DiskUsedPercent:0}% usado) · limite {_config.Disk.Threshold:0}%";
    }

    /// <summary>Aplica limites alterados nas configurações.</summary>
    public void ApplyConfig()
    {
        RefreshThresholds();
        SetTopmost(_config.Widget.AlwaysOnTop, persist: false);
        ApplyOpacity(Math.Clamp(_config.Widget.Opacity, 0.2, 1.0) * 100, persist: false);
    }

    private void RefreshThresholds()
    {
        CpuGauge.Threshold = _config.Cpu.Threshold;
        RamGauge.Threshold = _config.Ram.Threshold;
        DiskGauge.Threshold = _config.Disk.Threshold;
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

        if (e.ClickCount == 2)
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

        if (IsMouseCaptured) ReleaseMouseCapture();

        if (!_dragging) return;

        _dragging = false;
        _config.Widget.Left = Left;
        _config.Widget.Top = Top;
        ConfigStore.Save(_config);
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

    private void RestorePosition()
    {
        if (_config.Widget.Left is { } left && _config.Widget.Top is { } top && IsOnScreen(left, top))
        {
            Left = left;
            Top = top;
            return;
        }

        // Posição inicial: canto inferior direito da área de trabalho.
        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - EdgeMargin;
        Top = area.Bottom - 210 - EdgeMargin;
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
}
