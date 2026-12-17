using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FinanzasApp.Models;

namespace FinanzasApp.Controls;

public class DonutChartControl : FrameworkElement
{
    public static readonly DependencyProperty ItemsProperty =
        DependencyProperty.Register(nameof(Items), typeof(IEnumerable<CategoriaFugaResumen>), typeof(DonutChartControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterTitleProperty =
        DependencyProperty.Register(nameof(CenterTitle), typeof(string), typeof(DonutChartControl),
            new FrameworkPropertyMetadata("Total Perdido", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CenterValueProperty =
        DependencyProperty.Register(nameof(CenterValue), typeof(string), typeof(DonutChartControl),
            new FrameworkPropertyMetadata("S/ 0.00", FrameworkPropertyMetadataOptions.AffectsRender));

    public IEnumerable<CategoriaFugaResumen>? Items
    {
        get => (IEnumerable<CategoriaFugaResumen>?)GetValue(ItemsProperty);
        set => SetValue(ItemsProperty, value);
    }

    public string CenterTitle
    {
        get => (string)GetValue(CenterTitleProperty);
        set => SetValue(CenterTitleProperty, value);
    }

    public string CenterValue
    {
        get => (string)GetValue(CenterValueProperty);
        set => SetValue(CenterValueProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 40 || height < 40) return;

        var size = Math.Min(width, height);
        var outerR = (size / 2.0) - 8.0;
        var innerR = outerR * 0.60;
        var center = new Point(width / 2.0, height / 2.0);

        var bgRingBrush = FinanceConstants.BrushFromHex("#EAEAEA");
        var holeBrush = FinanceConstants.BrushFromHex("#FFFFFF");
        var borderPen = new Pen(FinanceConstants.BrushFromHex("#D4D4D4"), 1.2);
        var sepPen = new Pen(holeBrush, 2.0);

        dc.DrawEllipse(bgRingBrush, null, center, outerR, outerR);

        var list = Items?.Where(i => i.Total > 0).ToList() ?? [];
        var total = list.Sum(i => (double)i.Total);

        if (total > 0)
        {
            double startDeg = -90.0;
            foreach (var item in list)
            {
                double sweepDeg = ((double)item.Total / total) * 360.0;
                if (sweepDeg >= 359.95)
                {
                    dc.DrawEllipse(item.CategoriaBrush, null, center, outerR, outerR);
                }
                else
                {
                    var geom = CreatePieSlice(center, outerR, startDeg, sweepDeg);
                    dc.DrawGeometry(item.CategoriaBrush, sepPen, geom);
                }
                startDeg += sweepDeg;
            }
        }

        dc.DrawEllipse(holeBrush, borderPen, center, innerR, innerR);

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var titleFt = new FormattedText(
            CenterTitle ?? "",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            12,
            FinanceConstants.BrushFromHex("#525252"),
            dpi);

        var valueFt = new FormattedText(
            CenterValue ?? "",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
            17,
            FinanceConstants.BrushFromHex("#111111"),
            dpi);

        dc.DrawText(titleFt, new Point(center.X - titleFt.Width / 2.0, center.Y - titleFt.Height - 2));
        dc.DrawText(valueFt, new Point(center.X - valueFt.Width / 2.0, center.Y + 2));
    }

    private static StreamGeometry CreatePieSlice(Point center, double radius, double startDeg, double sweepDeg)
    {
        var startRad = startDeg * Math.PI / 180.0;
        var endRad = (startDeg + sweepDeg) * Math.PI / 180.0;

        var p1 = new Point(center.X + radius * Math.Cos(startRad), center.Y + radius * Math.Sin(startRad));
        var p2 = new Point(center.X + radius * Math.Cos(endRad), center.Y + radius * Math.Sin(endRad));

        var geom = new StreamGeometry();
        using var ctx = geom.Open();
        ctx.BeginFigure(center, isFilled: true, isClosed: true);
        ctx.LineTo(p1, isStroked: true, isSmoothJoin: false);
        ctx.ArcTo(
            p2,
            new Size(radius, radius),
            rotationAngle: 0,
            isLargeArc: sweepDeg > 180.0,
            sweepDirection: SweepDirection.Clockwise,
            isStroked: false,
            isSmoothJoin: false);
        geom.Freeze();
        return geom;
    }
}
