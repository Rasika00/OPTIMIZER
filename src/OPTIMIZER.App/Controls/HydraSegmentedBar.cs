using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OPTIMIZER.App.Controls;

/// <summary>
/// Tactical segmented progress / telemetry meter inspired by the HYDRA HUD loading & vertical scale bars.
/// Renders crisp rectangular blocks transitioning between primary coral, secondary sage-cream, and inactive slate.
/// </summary>
public sealed class HydraSegmentedBar : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty =
        DependencyProperty.Register(nameof(Progress), typeof(double), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentCountProperty =
        DependencyProperty.Register(nameof(SegmentCount), typeof(int), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(18, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentGapProperty =
        DependencyProperty.Register(nameof(SegmentGap), typeof(double), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(2.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OrientationProperty =
        DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(Orientation.Horizontal, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowFrameProperty =
        DependencyProperty.Register(nameof(ShowFrame), typeof(bool), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PrimaryBrushProperty =
        DependencyProperty.Register(nameof(PrimaryBrush), typeof(Brush), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xF0, 0x5D, 0x4E)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryBrushProperty =
        DependencyProperty.Register(nameof(SecondaryBrush), typeof(Brush), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xE3, 0xE9, 0xD8)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(nameof(TrackBrush), typeof(Brush), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x36, 0x34, 0x42)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FrameBrushProperty =
        DependencyProperty.Register(nameof(FrameBrush), typeof(Brush), typeof(HydraSegmentedBar),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x52, 0x4F, 0x62)), FrameworkPropertyMetadataOptions.AffectsRender));

    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    public int SegmentCount { get => (int)GetValue(SegmentCountProperty); set => SetValue(SegmentCountProperty, value); }
    public double SegmentGap { get => (double)GetValue(SegmentGapProperty); set => SetValue(SegmentGapProperty, value); }
    public Orientation Orientation { get => (Orientation)GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }
    public bool ShowFrame { get => (bool)GetValue(ShowFrameProperty); set => SetValue(ShowFrameProperty, value); }
    public Brush PrimaryBrush { get => (Brush)GetValue(PrimaryBrushProperty); set => SetValue(PrimaryBrushProperty, value); }
    public Brush SecondaryBrush { get => (Brush)GetValue(SecondaryBrushProperty); set => SetValue(SecondaryBrushProperty, value); }
    public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public Brush FrameBrush { get => (Brush)GetValue(FrameBrushProperty); set => SetValue(FrameBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        int count = Math.Max(2, SegmentCount);
        if (w <= 4 || h <= 4) return;

        double pad = ShowFrame ? 3.0 : 0.0;
        if (ShowFrame)
        {
            var pen = new Pen(FrameBrush, 1.0);
            pen.Freeze();
            dc.DrawRectangle(null, pen, new Rect(0.5, 0.5, Math.Max(1, w - 1), Math.Max(1, h - 1)));
        }

        double innerW = Math.Max(1, w - pad * 2);
        double innerH = Math.Max(1, h - pad * 2);
        double clamped = Math.Clamp(Progress, 0.0, 1.0);
        int activeCount = (int)Math.Round(clamped * count);
        int coralCount = Math.Max(0, (int)Math.Floor(activeCount * 0.45));

        if (Orientation == Orientation.Horizontal)
        {
            double gap = Math.Min(SegmentGap, innerW / (count * 2.5));
            double segW = Math.Max(1.0, (innerW - gap * (count - 1)) / count);
            for (int i = 0; i < count; i++)
            {
                double x = pad + i * (segW + gap);
                Brush fill = i < activeCount
                    ? (i < coralCount ? PrimaryBrush : SecondaryBrush)
                    : TrackBrush;
                dc.DrawRectangle(fill, null, new Rect(x, pad, segW, innerH));
            }
        }
        else
        {
            double gap = Math.Min(SegmentGap, innerH / (count * 2.5));
            double segH = Math.Max(1.0, (innerH - gap * (count - 1)) / count);
            for (int i = 0; i < count; i++)
            {
                // Fill bottom-to-top
                int inv = count - 1 - i;
                double y = pad + inv * (segH + gap);
                Brush fill = i < activeCount
                    ? (i < coralCount ? PrimaryBrush : SecondaryBrush)
                    : TrackBrush;
                dc.DrawRectangle(fill, null, new Rect(pad, y, innerW, segH));
            }
        }
    }
}
