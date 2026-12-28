using System;
using System.Windows;
using System.Windows.Media;

namespace OPTIMIZER.App.Controls;

/// <summary>
/// Symmetric chevron telemetry divider band inspired by the HYDRA HUD chevron ribbon below the main title.
/// </summary>
public sealed class HydraChevronStrip : FrameworkElement
{
    public static readonly DependencyProperty PrimaryBrushProperty =
        DependencyProperty.Register(nameof(PrimaryBrush), typeof(Brush), typeof(HydraChevronStrip),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xF0, 0x5D, 0x4E)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryBrushProperty =
        DependencyProperty.Register(nameof(SecondaryBrush), typeof(Brush), typeof(HydraChevronStrip),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xE3, 0xE9, 0xD8)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(nameof(TrackBrush), typeof(Brush), typeof(HydraChevronStrip),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x47, 0x45, 0x56)), FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush PrimaryBrush { get => (Brush)GetValue(PrimaryBrushProperty); set => SetValue(PrimaryBrushProperty, value); }
    public Brush SecondaryBrush { get => (Brush)GetValue(SecondaryBrushProperty); set => SetValue(SecondaryBrushProperty, value); }
    public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 30 || h < 6) return;

        double cx = w * 0.5;
        double cy = h * 0.5;
        double halfH = Math.Min(h * 0.45, 6.0);
        double step = Math.Max(7.0, halfH * 1.4);

        // Center diamond node
        var diamond = new StreamGeometry();
        using (var ctx = diamond.Open())
        {
            ctx.BeginFigure(new Point(cx, cy - halfH), true, true);
            ctx.LineTo(new Point(cx + halfH * 1.1, cy), true, false);
            ctx.LineTo(new Point(cx, cy + halfH), true, false);
            ctx.LineTo(new Point(cx - halfH * 1.1, cy), true, false);
        }
        diamond.Freeze();
        dc.DrawGeometry(PrimaryBrush, null, diamond);

        int pairs = Math.Min(18, (int)((w * 0.5 - halfH * 2.0) / step));
        var coralPen = new Pen(PrimaryBrush, 2.0) { LineJoin = PenLineJoin.Miter };
        var ivoryPen = new Pen(SecondaryBrush, 1.8) { LineJoin = PenLineJoin.Miter };
        var mutedPen = new Pen(TrackBrush, 1.5) { LineJoin = PenLineJoin.Miter };
        coralPen.Freeze();
        ivoryPen.Freeze();
        mutedPen.Freeze();

        for (int i = 1; i <= pairs; i++)
        {
            double offset = halfH * 1.3 + i * step;
            Pen pen = i <= 3 ? coralPen : (i <= 7 ? ivoryPen : mutedPen);

            // Left chevron pointing left (<)
            DrawChevron(dc, cx - offset, cy, halfH, -1, pen);
            // Right chevron pointing right (>)
            DrawChevron(dc, cx + offset, cy, halfH, +1, pen);
        }
    }

    private static void DrawChevron(DrawingContext dc, double tipX, double cy, double halfH, int dir, Pen pen)
    {
        double wingX = tipX - dir * (halfH * 0.75);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(wingX, cy - halfH), false, false);
            ctx.LineTo(new Point(tipX, cy), true, false);
            ctx.LineTo(new Point(wingX, cy + halfH), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
}
