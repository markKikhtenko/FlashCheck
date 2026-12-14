using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FlashCheck.Core.Models;

namespace FlashCheck.App.Controls;

/// <summary>
/// График скорости чтения/записи в реальном времени. Рисуется вручную в OnRender:
/// без сторонних библиотек, перерисовка по свойству SamplesVersion.
/// </summary>
public sealed class SpeedChartControl : FrameworkElement
{
    private static readonly Typeface ChartTypeface = new("Segoe UI");
    private const double Top = 8;
    private const double Bottom = 16;

    public static readonly DependencyProperty SamplesVersionProperty = DependencyProperty.Register(
        nameof(SamplesVersion), typeof(int), typeof(SpeedChartControl),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<SpeedSample>), typeof(SpeedChartControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public int SamplesVersion
    {
        get => (int)GetValue(SamplesVersionProperty);
        set => SetValue(SamplesVersionProperty, value);
    }

    public IReadOnlyList<SpeedSample>? Points
    {
        get => (IReadOnlyList<SpeedSample>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public SpeedChartControl() => ClipToBounds = true;

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        double width = ActualWidth;
        double height = ActualHeight;

        var background = TryFindResource("FieldBrush") as Brush ?? Brushes.Transparent;
        var textBrush = TryFindResource("MutedBrush") as Brush ?? Brushes.Gray;
        var gridPen = new Pen(textBrush.Clone(), 0.5) { DashStyle = DashStyles.Dash };
        gridPen.Brush.Opacity = 0.3;

        context.DrawRectangle(background, null, new Rect(0, 0, width, height));

        var points = Points;
        if (points is not { Count: > 1 })
        {
            DrawText(context, "нет данных: запустите проверку", 12, textBrush, (width / 2) - 80, height / 2 - 8);
            return;
        }

        double maxSpeed = Math.Max(1.0, points.Max(p => Math.Max(p.WriteMbps, p.ReadMbps)) * 1.12);
        double maxTime = Math.Max(0.001, points[^1].TimeSeconds);

        for (int i = 1; i <= 4; i++)
        {
            double y = Top + i * (height - Top - Bottom) / 4;
            context.DrawLine(gridPen, new Point(0, y), new Point(width, y));
            string label = (maxSpeed * (1 - i / 4.0)).ToString("F0", CultureInfo.InvariantCulture);
            DrawText(context, label, 10, textBrush, 3, y - 13);
        }

        DrawSeries(context, points, maxSpeed, maxTime, width, height,
            p => p.WriteMbps, new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B)));
        DrawSeries(context, points, maxSpeed, maxTime, width, height,
            p => p.ReadMbps, new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)));

        var timeLabel = new FormattedText($"{maxTime:0} с", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            ChartTypeface, 10, textBrush, PixelsPerDip);
        context.DrawText(timeLabel, new Point(width - timeLabel.Width - 3, height - 14));

        var legend = new FormattedText("— запись   — чтение", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            ChartTypeface, 10, textBrush, PixelsPerDip);
        context.DrawText(legend, new Point(width - legend.Width - 3, 4));
    }

    private void DrawSeries(DrawingContext context, IReadOnlyList<SpeedSample> points,
        double maxSpeed, double maxTime, double width, double height,
        Func<SpeedSample, double> value, Brush brush)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var stream = geometry.Open())
        {
            bool started = false;
            foreach (var point in points)
            {
                double v = value(point);
                if (v <= 0) continue;
                double x = point.TimeSeconds / maxTime * width;
                double y = height - Bottom - v / maxSpeed * (height - Top - Bottom);
                if (!started)
                {
                    stream.BeginFigure(new Point(x, y), false, false);
                    started = true;
                }
                else
                {
                    stream.LineTo(new Point(x, y), true, false);
                }
            }
        }
        geometry.Freeze();
        var pen = new Pen(brush, 2) { LineJoin = PenLineJoin.Round };
        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawText(DrawingContext context, string text, double size, Brush brush, double x, double y)
    {
        var formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            ChartTypeface, size, brush, PixelsPerDip);
        context.DrawText(formatted, new Point(x, y));
    }
}
