using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace OPTIMIZER.App.Controls;

/// <summary>
/// Lightweight vector semi-circular segmented arc gauge inspired by the HYDRA HUD centerpiece.
/// Renders outer dense tick marks, an inner segmented ivory ring, bold radial progress blocks,
/// a target-threshold marker, a center needle, and a digital telemetry readout.
/// </summary>
public sealed class HydraArcGauge : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(nameof(Value), typeof(double), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata(120.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TargetMarkerProperty =
        DependencyProperty.Register(nameof(TargetMarker), typeof(double), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata(60.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DisplayTextProperty =
        DependencyProperty.Register(nameof(DisplayText), typeof(string), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata("—", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SubLabelProperty =
        DependencyProperty.Register(nameof(SubLabel), typeof(string), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata("TELEMETRY", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UnitTextProperty =
        DependencyProperty.Register(nameof(UnitText), typeof(string), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata("FPS", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PrimaryBrushProperty =
        DependencyProperty.Register(nameof(PrimaryBrush), typeof(Brush), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xF0, 0x5D, 0x4E)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SecondaryBrushProperty =
        DependencyProperty.Register(nameof(SecondaryBrush), typeof(Brush), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xE3, 0xE9, 0xD8)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty =
        DependencyProperty.Register(nameof(TrackBrush), typeof(Brush), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x3E, 0x3C, 0x4C)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MutedTextBrushProperty =
        DependencyProperty.Register(nameof(MutedTextBrush), typeof(Brush), typeof(HydraArcGauge),
            new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x9C, 0x9A, 0xA8)), FrameworkPropertyMetadataOptions.AffectsRender));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double TargetMarker { get => (double)GetValue(TargetMarkerProperty); set => SetValue(TargetMarkerProperty, value); }
    public string DisplayText { get => (string)GetValue(DisplayTextProperty); set => SetValue(DisplayTextProperty, value); }
    public string SubLabel { get => (string)GetValue(SubLabelProperty); set => SetValue(SubLabelProperty, value); }
    public string UnitText { get => (string)GetValue(UnitTextProperty); set => SetValue(UnitTextProperty, value); }
    public Brush PrimaryBrush { get => (Brush)GetValue(PrimaryBrushProperty); set => SetValue(PrimaryBrushProperty, value); }
    public Brush SecondaryBrush { get => (Brush)GetValue(SecondaryBrushProperty); set => SetValue(SecondaryBrushProperty, value); }
    public Brush TrackBrush { get => (Brush)GetValue(TrackBrushProperty); set => SetValue(TrackBrushProperty, value); }
    public Brush MutedTextBrush { get => (Brush)GetValue(MutedTextBrushProperty); set => SetValue(MutedTextBrushProperty, value); }

    private static readonly Typeface ValueTypeface = new(new FontFamily("Bahnschrift, Consolas, Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Typeface LabelTypeface = new(new FontFamily("Cascadia Mono, Consolas, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        double w = ActualWidth;
        double h = ActualHeight;
        if (w < 40 || h < 40) return;

        double maxVal = Math.Max(1.0, Maximum);
        double clampedVal = Math.Clamp(Value, 0.0, maxVal);
        double ratio = clampedVal / maxVal;
        double targetRatio = Math.Clamp(TargetMarker / maxVal, 0.0, 1.0);

        // Reserve bottom 38px below pivot hub for non-overlapping digital readout + caption
        double cy = h - 38;
        double radius = Math.Min(w * 0.42, Math.Max(28, cy - 11));
        double cx = w * 0.5;

        const double startDeg = 188.0; // Left-bottom slightly below horizontal
        const double sweepDeg = 196.0; // Sweeps clockwise over top to right-bottom

        double outerR = radius;
        double outerInnerR = radius * 0.85;
        double midArcR = radius * 0.77;
        double blockOuterR = radius * 0.69;
        double blockInnerR = radius * 0.56;

        // 1. Outer dense tick ring (40 ticks)
        const int outerTicks = 40;
        var primaryTickPen = new Pen(PrimaryBrush, 2.0) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        var mutedTickPen = new Pen(TrackBrush, 1.6) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        primaryTickPen.Freeze();
        mutedTickPen.Freeze();

        int activeOuterCount = (int)Math.Round(outerTicks * (ratio > 0 ? ratio : targetRatio * 0.72));
        for (int i = 0; i <= outerTicks; i++)
        {
            double frac = (double)i / outerTicks;
            double angleRad = DegreesToRadians(startDeg + frac * sweepDeg);
            var p1 = PolarPoint(cx, cy, outerInnerR, angleRad);
            var p2 = PolarPoint(cx, cy, outerR, angleRad);
            bool isActive = ratio > 0 ? i <= activeOuterCount : frac <= targetRatio;
            dc.DrawLine(isActive ? primaryTickPen : mutedTickPen, p1, p2);
        }

        // 2. Target threshold triangle marker on outer rim
        if (TargetMarker > 0)
        {
            double targetRad = DegreesToRadians(startDeg + targetRatio * sweepDeg);
            var tip = PolarPoint(cx, cy, outerR + 1.5, targetRad);
            var left = PolarPoint(cx, cy, outerR + 8.0, targetRad - 0.055);
            var right = PolarPoint(cx, cy, outerR + 8.0, targetRad + 0.055);
            var tri = new StreamGeometry();
            using (var ctx = tri.Open())
            {
                ctx.BeginFigure(tip, true, true);
                ctx.LineTo(left, true, false);
                ctx.LineTo(right, true, false);
            }
            tri.Freeze();
            dc.DrawGeometry(PrimaryBrush, null, tri);
        }

        // 3. Middle dashed ivory/sage accent arc
        const int midSegments = 12;
        var ivoryPen = new Pen(SecondaryBrush, 2.6) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        var dimMidPen = new Pen(TrackBrush, 2.0) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
        ivoryPen.Freeze();
        dimMidPen.Freeze();

        double segStep = sweepDeg / midSegments;
        for (int i = 0; i < midSegments; i++)
        {
            double a0 = startDeg + i * segStep + 1.8;
            double a1 = startDeg + (i + 1) * segStep - 1.8;
            double midFrac = (i + 0.5) / midSegments;
            bool highlight = ratio > 0 ? midFrac <= ratio : (i >= 2 && i <= 8);
            DrawArcSegment(dc, cx, cy, midArcR, a0, a1, highlight ? ivoryPen : dimMidPen);
        }

        // 4. Inner bold segmented radial blocks (16 blocks)
        const int innerBlocks = 16;
        double blockStep = sweepDeg / innerBlocks;
        int activeBlocks = (int)Math.Round(innerBlocks * ratio);

        for (int i = 0; i < innerBlocks; i++)
        {
            double a0 = startDeg + i * blockStep + 1.4;
            double a1 = startDeg + (i + 1) * blockStep - 1.4;
            Brush fill = TrackBrush;
            if (ratio > 0 && i < activeBlocks)
            {
                // Leading 2 blocks glow in sage-cream, rest in Hydra coral
                fill = i >= activeBlocks - 2 ? SecondaryBrush : PrimaryBrush;
            }
            else if (ratio <= 0 && i == 0)
            {
                fill = PrimaryBrush;
            }

            DrawWedgeBlock(dc, cx, cy, blockInnerR, blockOuterR, a0, a1, fill);
        }

        // 5. Center pointer needle & pivot hub
        double needleDeg = startDeg + (ratio > 0 ? ratio : 0.08) * sweepDeg;
        double needleRad = DegreesToRadians(needleDeg);
        var needleTip = PolarPoint(cx, cy, blockInnerR - 4.0, needleRad);
        var needleLeft = PolarPoint(cx, cy, 6.0, needleRad - Math.PI / 2.0);
        var needleRight = PolarPoint(cx, cy, 6.0, needleRad + Math.PI / 2.0);

        var needleGeo = new StreamGeometry();
        using (var ctx = needleGeo.Open())
        {
            ctx.BeginFigure(needleTip, true, true);
            ctx.LineTo(needleLeft, true, false);
            ctx.LineTo(needleRight, true, false);
        }
        needleGeo.Freeze();
        dc.DrawGeometry(SecondaryBrush, null, needleGeo);

        // Pivot ring
        var pivotPen = new Pen(SecondaryBrush, 1.5);
        pivotPen.Freeze();
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x17, 0x16, 0x1E)), pivotPen, new Point(cx, cy), 6.5, 6.5);
        dc.DrawEllipse(PrimaryBrush, null, new Point(cx, cy), 2.5, 2.5);

        // 6. Digital readout below hub (strictly separated from sub-label)
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        var valueFt = new FormattedText(
            string.IsNullOrWhiteSpace(DisplayText) ? "—" : DisplayText,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            ValueTypeface,
            Math.Clamp(radius * 0.25, 14, 18),
            SecondaryBrush,
            dpi);

        double valueY = cy + 6;
        dc.DrawText(valueFt, new Point(cx - valueFt.Width / 2.0, valueY));

        if (!string.IsNullOrWhiteSpace(SubLabel))
        {
            string caption = string.IsNullOrWhiteSpace(UnitText) ? SubLabel : $"{SubLabel} // {UnitText}";
            var labelFt = new FormattedText(
                caption.ToUpperInvariant(),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                LabelTypeface,
                9.0,
                MutedTextBrush,
                dpi);
            double labelY = valueY + valueFt.Height - 1;
            dc.DrawText(labelFt, new Point(cx - labelFt.Width / 2.0, labelY));
        }
    }

    private static void DrawArcSegment(DrawingContext dc, double cx, double cy, double r, double startDeg, double endDeg, Pen pen)
    {
        var p0 = PolarPoint(cx, cy, r, DegreesToRadians(startDeg));
        var p1 = PolarPoint(cx, cy, r, DegreesToRadians(endDeg));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, Math.Abs(endDeg - startDeg) > 180, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private static void DrawWedgeBlock(DrawingContext dc, double cx, double cy, double innerR, double outerR, double startDeg, double endDeg, Brush fill)
    {
        double a0 = DegreesToRadians(startDeg);
        double a1 = DegreesToRadians(endDeg);
        var pOut0 = PolarPoint(cx, cy, outerR, a0);
        var pOut1 = PolarPoint(cx, cy, outerR, a1);
        var pIn1 = PolarPoint(cx, cy, innerR, a1);
        var pIn0 = PolarPoint(cx, cy, innerR, a0);

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(pOut0, true, true);
            ctx.LineTo(pOut1, true, false);
            ctx.LineTo(pIn1, true, false);
            ctx.LineTo(pIn0, true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(fill, null, geo);
    }

    private static double DegreesToRadians(double deg) => deg * Math.PI / 180.0;

    private static Point PolarPoint(double cx, double cy, double r, double rad)
        => new(cx + r * Math.Cos(rad), cy + r * Math.Sin(rad));
}
