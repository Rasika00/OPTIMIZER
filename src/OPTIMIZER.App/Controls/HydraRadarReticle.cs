using System;
using System.Windows;
using System.Windows.Media;

namespace OPTIMIZER.App.Controls;

/// <summary>
/// Compact tactical radar / targeting reticle inspired by the top-right and bottom-right HYDRA HUD dials.
/// Pure vector rendering with zero timer/animation overhead when idle.
/// </summary>
public sealed class HydraRadarReticle : FrameworkElement
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(HydraRadarReticle),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PrimaryBrushProperty =
        DependencyProperty.Register(nameof(PrimaryBrush), typeof(Brush), typeof(HydraRadarReticle),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xF0, 0x5D, 0x4E)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryBrushProperty =
        DependencyProperty.Register(nameof(SecondaryBrush), typeof(Brush), typeof(HydraRadarReticle),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xE3, 0xE9, 0xD8)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty =
        DependencyProperty.Register(nameof(GridBrush), typeof(Brush), typeof(HydraRadarReticle),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x45, 0x43, 0x54)), FrameworkPropertyMetadataOptions.AffectsRender));

    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public Brush PrimaryBrush { get => (Brush)GetValue(PrimaryBrushProperty); set => SetValue(PrimaryBrushProperty, value); }
    public Brush SecondaryBrush { get => (Brush)GetValue(SecondaryBrushProperty); set => SetValue(SecondaryBrushProperty, value); }
    public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        double r = Math.Min(w, h) * 0.46;
        if (r < 10) return;

        double cx = w * 0.5;
        double cy = h * 0.5;

        var gridPen = new Pen(GridBrush, 0.9);
        var dashedPen = new Pen(GridBrush, 0.9) { DashStyle = new DashStyle(new[] { 2.0, 3.0 }, 0) };
        var ivoryPen = new Pen(SecondaryBrush, 1.8);
        var coralPen = new Pen(PrimaryBrush, 1.6);
        gridPen.Freeze();
        dashedPen.Freeze();
        ivoryPen.Freeze();
        coralPen.Freeze();

        // Concentric rings
        dc.DrawEllipse(null, gridPen, new Point(cx, cy), r * 0.92, r * 0.92);
        dc.DrawEllipse(null, dashedPen, new Point(cx, cy), r * 0.65, r * 0.65);
        dc.DrawEllipse(null, gridPen, new Point(cx, cy), r * 0.36, r * 0.36);

        // Orthogonal & diagonal crosshair spokes
        dc.DrawLine(gridPen, new Point(cx - r * 0.92, cy), new Point(cx + r * 0.92, cy));
        dc.DrawLine(gridPen, new Point(cx, cy - r * 0.92), new Point(cx, cy + r * 0.92));

        double diag = r * 0.65;
        dc.DrawLine(dashedPen, new Point(cx - diag, cy - diag), new Point(cx + diag, cy + diag));
        dc.DrawLine(dashedPen, new Point(cx - diag, cy + diag), new Point(cx + diag, cy - diag));

        // Outer C-arc in sage-cream (like top-right HYDRA radar shroud)
        DrawArc(dc, cx, cy, r, 115, 345, ivoryPen);
        // Secondary coral lock arc
        DrawArc(dc, cx, cy, r * 0.92, IsActive ? -50 : -20, IsActive ? 85 : 55, coralPen);

        // Tactical blip dots
        dc.DrawEllipse(PrimaryBrush, null, new Point(cx - r * 0.34, cy - r * 0.38), 2.2, 2.2);
        dc.DrawEllipse(PrimaryBrush, null, new Point(cx + r * 0.42, cy - r * 0.16), 1.8, 1.8);
        dc.DrawEllipse(SecondaryBrush, null, new Point(cx - r * 0.18, cy + r * 0.46), 1.9, 1.9);

        // Center lock core
        dc.DrawEllipse(null, IsActive ? coralPen : ivoryPen, new Point(cx, cy), r * 0.16, r * 0.16);
        dc.DrawEllipse(IsActive ? PrimaryBrush : SecondaryBrush, null, new Point(cx, cy), 2.5, 2.5);
    }

    private static void DrawArc(DrawingContext dc, double cx, double cy, double r, double startDeg, double endDeg, Pen pen)
    {
        double a0 = startDeg * Math.PI / 180.0;
        double a1 = endDeg * Math.PI / 180.0;
        var p0 = new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0));
        var p1 = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1));

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, Math.Abs(endDeg - startDeg) > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }
}
