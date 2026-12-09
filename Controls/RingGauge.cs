using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PcGuardian.Controls;

/// <summary>Medidor circular desenhado diretamente (sem dependências externas).</summary>
public sealed class RingGauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThresholdProperty = DependencyProperty.Register(
        nameof(Threshold), typeof(double), typeof(RingGauge),
        new FrameworkPropertyMetadata(70.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(RingGauge),
        new FrameworkPropertyMetadata("Métrica", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SubLabelProperty = DependencyProperty.Register(
        nameof(SubLabel), typeof(string), typeof(RingGauge),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        nameof(Accent), typeof(Color), typeof(RingGauge),
        new FrameworkPropertyMetadata(Color.FromRgb(0x38, 0xBD, 0xF8), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WarningProperty = DependencyProperty.Register(
        nameof(Warning), typeof(Color), typeof(RingGauge),
        new FrameworkPropertyMetadata(Color.FromRgb(0xF5, 0x9E, 0x0B), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Color), typeof(RingGauge),
        new FrameworkPropertyMetadata(Color.FromRgb(0x1E, 0x29, 0x3B), FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Threshold
    {
        get => (double)GetValue(ThresholdProperty);
        set => SetValue(ThresholdProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string SubLabel
    {
        get => (string)GetValue(SubLabelProperty);
        set => SetValue(SubLabelProperty, value);
    }

    public Color Accent
    {
        get => (Color)GetValue(AccentProperty);
        set => SetValue(AccentProperty, value);
    }

    public Color Warning
    {
        get => (Color)GetValue(WarningProperty);
        set => SetValue(WarningProperty, value);
    }

    public Color Track
    {
        get => (Color)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    private const double StartAngle = 135;
    private const double TotalSweep = 270;
    private const double Thickness = 11;

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 20 || height < 20) return;

        var radius = Math.Min(width, height) / 2 - Thickness - 2;
        var center = new Point(width / 2, height / 2);

        var trackPen = new Pen(Brush(Track), Thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        dc.DrawGeometry(null, trackPen, BuildArc(center, radius, StartAngle, TotalSweep));

        var value = Math.Clamp(Value, 0, 100);
        var isWarning = value >= Threshold;
        var accent = isWarning ? Warning : Accent;

        var sweep = TotalSweep * value / 100.0;
        if (sweep > 0.5)
        {
            var valuePen = new Pen(Brush(accent), Thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawGeometry(null, valuePen, BuildArc(center, radius, StartAngle, sweep));
        }

        // marca do limite configurado
        var thresholdAngle = StartAngle + TotalSweep * Math.Clamp(Threshold, 0, 100) / 100.0;
        var inner = PointOnCircle(center, radius - Thickness / 2 - 1, thresholdAngle);
        var outer = PointOnCircle(center, radius + Thickness / 2 + 1, thresholdAngle);
        dc.DrawLine(new Pen(Brush(Color.FromRgb(0x94, 0xA3, 0xB8), 190), 1.4), inner, outer);

        // textos
        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var valueSize = Math.Clamp(height * 0.19, 20, 34);

        var valueText = new FormattedText(
            value.ToString("0", CultureInfo.CurrentCulture) + "%",
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            valueSize, Brush(isWarning ? accent : Color.FromRgb(0xE5, 0xE7, 0xEB)), pixelsPerDip);

        dc.DrawText(valueText, new Point(center.X - valueText.Width / 2, center.Y - valueText.Height / 2 - 10));

        var titleText = new FormattedText(
            Title ?? "", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Medium, FontStretches.Normal),
            11.5, Brush(Color.FromRgb(0x94, 0xA3, 0xB8)), pixelsPerDip);

        dc.DrawText(titleText, new Point(center.X - titleText.Width / 2, center.Y + valueSize * 0.62));

        if (!string.IsNullOrWhiteSpace(SubLabel))
        {
            var subText = new FormattedText(
                SubLabel, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                10, Brush(Color.FromRgb(0x64, 0x74, 0x8B)), pixelsPerDip);

            dc.DrawText(subText, new Point(center.X - subText.Width / 2, center.Y + valueSize * 0.62 + 16));
        }
    }

    private static SolidColorBrush Brush(Color color) => Brush(color, 255);

    private static SolidColorBrush Brush(Color color, byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    private static Point PointOnCircle(Point center, double radius, double angleDegrees)
    {
        var radians = angleDegrees * Math.PI / 180.0;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }

    private static Geometry BuildArc(Point center, double radius, double startAngle, double sweepAngle)
    {
        var start = PointOnCircle(center, radius, startAngle);
        var end = PointOnCircle(center, radius, startAngle + sweepAngle);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(start, isFilled: false, isClosed: false);
            ctx.ArcTo(end, new Size(radius, radius), 0,
                isLargeArc: sweepAngle > 180,
                SweepDirection.Clockwise,
                isStroked: true,
                isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }
}
