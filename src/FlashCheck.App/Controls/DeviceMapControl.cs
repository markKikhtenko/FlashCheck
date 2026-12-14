using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FlashCheck.Core.Engine;
using FlashCheck.Core.Models;
using FlashCheck.App.ViewModels;

namespace FlashCheck.App.Controls;

/// <summary>
/// Визуальная карта накопителя: полоса из цветных сегментов по состоянию областей
/// (проверено, повреждено, перезапись, ошибки, не проверено).
/// </summary>
public sealed class DeviceMapControl : FrameworkElement
{
    private static readonly Typeface MapTypeface = new("Segoe UI");

    public static readonly DependencyProperty MapVersionProperty = DependencyProperty.Register(
        nameof(MapVersion), typeof(int), typeof(DeviceMapControl),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments), typeof(IReadOnlyList<MapSegment>), typeof(DeviceMapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CapacityBytesProperty = DependencyProperty.Register(
        nameof(CapacityBytes), typeof(long), typeof(DeviceMapControl),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HeightPixelsProperty = DependencyProperty.Register(
        nameof(HeightPixels), typeof(double), typeof(DeviceMapControl),
        new FrameworkPropertyMetadata(30.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public int MapVersion
    {
        get => (int)GetValue(MapVersionProperty);
        set => SetValue(MapVersionProperty, value);
    }

    public IReadOnlyList<MapSegment>? Segments
    {
        get => (IReadOnlyList<MapSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    public long CapacityBytes
    {
        get => (long)GetValue(CapacityBytesProperty);
        set => SetValue(CapacityBytesProperty, value);
    }

    public double HeightPixels
    {
        get => (double)GetValue(HeightPixelsProperty);
        set => SetValue(HeightPixelsProperty, value);
    }

    public DeviceMapControl() => ClipToBounds = true;

    private double PixelsPerDip => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    protected override Size MeasureOverride(Size availableSize) =>
        new(availableSize.Width, HeightPixels);

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        double width = ActualWidth;
        double height = ActualHeight;
        var background = TryFindResource("FieldBrush") as Brush ?? Brushes.Transparent;
        var textBrush = TryFindResource("MutedBrush") as Brush ?? Brushes.Gray;
        var border = new Pen(textBrush.Clone(), 0.6);
        border.Brush.Opacity = 0.4;

        context.DrawRoundedRectangle(background, border, new Rect(0.5, 0.5, width - 1, height - 1), 5, 5);

        var segments = Segments;
        long capacity = CapacityBytes;
        if (segments is null || segments.Count == 0 || capacity <= 0) return;

        double x = 0;
        foreach (var segment in segments)
        {
            if (segment.LengthBytes <= 0) continue;
            double segmentWidth = Math.Max(0, segment.LengthBytes / (double)capacity * width);
            double nextX = Math.Min(width, x + segmentWidth);
            if (nextX - x >= 0.5)
            {
                var brush = new SolidColorBrush(UiColors.Brush(segment.State));
                brush.Freeze();
                context.DrawRectangle(brush, null, new Rect(x, 1, nextX - x, height - 2));
            }
            x = nextX;
            if (x >= width) break;
        }
        if (x < width)
        {
            var uncheckedBrush = new SolidColorBrush(UiColors.Brush(RegionState.Unchecked));
            uncheckedBrush.Freeze();
            context.DrawRectangle(uncheckedBrush, null, new Rect(x, 1, width - x, height - 2));
        }
    }
}
