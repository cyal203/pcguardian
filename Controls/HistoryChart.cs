using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PcGuardian.Controls;

/// <summary>Gráfico de linhas com até 3 séries (0–100%), grade e limites tracejados.</summary>
public sealed class HistoryChart : FrameworkElement
{
    public sealed record Series(string Label, Color Color, double[] Values, double Threshold);

    private IReadOnlyList<Series> _series = Array.Empty<Series>();
    private double _maxValue = 100;

    public void SetSeries(IReadOnlyList<Series> series, double maxValue = 100)
    {
        _series = series;
        _maxValue = maxValue <= 0 ? 100 : maxValue;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 60 || height < 40) return;

        const double left = 32;
        const double right = 10;
        const double top = 12;
        const double bottom = 14;

        var plotWidth = width - left - right;
        var plotHeight = height - top - bottom;
        if (plotWidth <= 0 || plotHeight <= 0) return;

        var pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(70, 0x33, 0x41, 0x55)), 1);
        var axisBrush = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));

        for (var i = 0; i <= 4; i++)
        {
            var value = _maxValue * (1 - i / 4.0);
            var y = top + plotHeight * i / 4.0;

            dc.DrawLine(gridPen, new Point(left, y), new Point(left + plotWidth, y));

            var label = new FormattedText(
                value.ToString("0", CultureInfo.CurrentCulture),
                CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 9, axisBrush, pixelsPerDip);

            dc.DrawText(label, new Point(left - label.Width - 8, y - label.Height / 2));
        }

        foreach (var series in _series)
        {
            if (series.Values.Length < 2) continue;

            var count = series.Values.Length;
            var stepX = plotWidth / Math.Max(1, count - 1);

            // linha do limite
            if (series.Threshold > 0)
            {
                var thresholdY = top + plotHeight * (1 - Math.Clamp(series.Threshold / _maxValue, 0, 1));
                var limitPen = new Pen(
                    new SolidColorBrush(Color.FromArgb(70, series.Color.R, series.Color.G, series.Color.B)), 1)
                {
                    DashStyle = new DashStyle(new double[] { 3, 4 }, 0)
                };
                dc.DrawLine(limitPen, new Point(left, thresholdY), new Point(left + plotWidth, thresholdY));
            }

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                var first = true;
                for (var i = 0; i < count; i++)
                {
                    var x = left + stepX * i;
                    var normalized = Math.Clamp(series.Values[i] / _maxValue, 0, 1);
                    var y = top + plotHeight * (1 - normalized);

                    if (first)
                    {
                        ctx.BeginFigure(new Point(x, y), isFilled: false, isClosed: false);
                        first = false;
                    }
                    else
                    {
                        ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
                    }
                }
            }

            geometry.Freeze();

            var pen = new Pen(new SolidColorBrush(series.Color), 1.8)
            {
                LineJoin = PenLineJoin.Round,
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            dc.DrawGeometry(null, pen, geometry);

            // ponto atual
            var lastNormalized = Math.Clamp(series.Values[count - 1] / _maxValue, 0, 1);
            var lastPoint = new Point(left + stepX * (count - 1), top + plotHeight * (1 - lastNormalized));
            dc.DrawEllipse(new SolidColorBrush(series.Color), null, lastPoint, 3, 3);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(45, series.Color.R, series.Color.G, series.Color.B)),
                null, lastPoint, 7, 7);
        }
    }
}
