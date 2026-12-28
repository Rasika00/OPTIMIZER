using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace OPTIMIZER.App.Controls;

/// <summary>
/// Double-walled hexagonal telemetry readout badge inspired by the top-center HYDRA hex modules (65, 25, 50, 83, 41).
/// </summary>
public sealed class HydraHexBadge : FrameworkElement
{
    public static readonly DependencyProperty ValueTextProperty =
        DependencyProperty.Register(nameof(ValueText), typeof(string), typeof(HydraHexBadge),
            new FrameworkPropertyMetadata("60", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CaptionProperty =
        DependencyProperty.Register(nameof(Caption), typeof(string), typeof(HydraHexBadge),
            new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PrimaryBrushProperty =
        DependencyProperty.Register(nameof(PrimaryBrush), typeof(Brush), typeof(HydraHexBadge),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xF0, 0x5D, 0x4E)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryBrushProperty =
        DependencyProperty.Register(nameof(SecondaryBrush), typeof(Brush), typeof(HydraHexBadge),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xE3, 0xE9, 0xD8)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty =
        DependencyProperty.Register(nameof(FillBrush), typeof(Brush), typeof(HydraHexBadge),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x18, 0x16, 0x20)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MutedTextBrushProperty =
        DependencyProperty.Register(nameof(MutedTextBrush), typeof(Brush), typeof(HydraHexBadge),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x9C, 0x9A, 0xA8)), FrameworkPropertyMetadataOptions.AffectsRender));

    public string ValueText { get => (string)GetValue(ValueTextProperty); set => SetValue(ValueTextProperty, value); }
    public string Caption { get => (string)GetValue(CaptionProperty); set => SetValue(CaptionProperty, value); }
    public Brush PrimaryBrush { get => (Brush)GetValue(PrimaryBrushProperty); set => SetValue(PrimaryBrushProperty, value); }
    public Brush SecondaryBrush { get => (Brush)GetValue(SecondaryBrushProperty); set => SetValue(SecondaryBrushProperty, value); }
    public Brush FillBrush { get => (Brush)GetValue(FillBrushProperty); set => SetValue(FillBrushProperty, value); }
    public Brush MutedTextBrush { get => (Brush)GetValue(MutedTextBrushProperty); set => SetValue(MutedTextBrushProperty, value); }

    private static readonly Typeface ValueTypeface = new(new FontFamily("Bahnschrift, Consolas, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface CaptionTypeface = new(new FontFamily("Cascadia Mono, Consolas, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 20 || h < 20) return;

        double cx = w * 0.5;
        double cy = h * 0.5;
        double outerR = Math.Min(w, h) * 0.48;
        double innerR = outerR * 0.80;

        // Pointy-top hexagon vertices
        var outerPts = CreateHexPoints(cx, cy, outerR);
        var innerPts = CreateHexPoints(cx, cy, innerR);

        // Fill inner body
        var outerGeo = BuildPolygon(outerPts);
        var innerGeo = BuildPolygon(innerPts);
        dc.DrawGeometry(FillBrush, null, outerGeo);

        var innerPen = new Pen(PrimaryBrush, 1.1);
        innerPen.Freeze();
        dc.DrawGeometry(null, innerPen, innerGeo);

        // Draw segmented outer hex edges (alternating ivory & coral accents like HYDRA)
        var ivoryPen = new Pen(SecondaryBrush, 1.6);
        var coralPen = new Pen(PrimaryBrush, 1.6);
        ivoryPen.Freeze();
        coralPen.Freeze();

        for (int i = 0; i < 6; i++)
        {
            var a = outerPts[i];
            var b = outerPts[(i + 1) % 6];
            dc.DrawLine((i % 2 == 0) ? ivoryPen : coralPen, a, b);
        }

        // Center text
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        bool hasCaption = !string.IsNullOrWhiteSpace(Caption);

        double valSize = Math.Clamp(outerR * (hasCaption ? 0.52 : 0.62), 10, 18);
        var valFt = new FormattedText(
            string.IsNullOrWhiteSpace(ValueText) ? "—" : ValueText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            ValueTypeface,
            valSize,
            SecondaryBrush,
            dpi);

        if (hasCaption)
        {
            var capFt = new FormattedText(
                Caption.ToUpperInvariant(),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                CaptionTypeface,
                Math.Clamp(outerR * 0.24, 7.5, 9.5),
                MutedTextBrush,
                dpi);

            double totalH = valFt.Height + capFt.Height - 2;
            dc.DrawText(valFt, new Point(cx - valFt.Width / 2.0, cy - totalH / 2.0));
            dc.DrawText(capFt, new Point(cx - capFt.Width / 2.0, cy - totalH / 2.0 + valFt.Height - 2));
        }
        else
        {
            dc.DrawText(valFt, new Point(cx - valFt.Width / 2.0, cy - valFt.Height / 2.0));
        }
    }

    private static Point[] CreateHexPoints(double cx, double cy, double r)
    {
        var pts = new Point[6];
        for (int i = 0; i < 6; i++)
        {
            double rad = (60.0 * i - 90.0) * Math.PI / 180.0;
            pts[i] = new Point(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
        }
        return pts;
    }

    private static StreamGeometry BuildPolygon(Point[] pts)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            for (int i = 1; i < pts.Length; i++)
                ctx.LineTo(pts[i], true, false);
        }
        geo.Freeze();
        return geo;
    }
}
