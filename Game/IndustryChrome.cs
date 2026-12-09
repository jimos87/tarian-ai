using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Media;

namespace SE2TARIAN.Game;

internal sealed class IndustryChrome(bool hazard = false) : Control
{
    internal static readonly IBrush ButtonFace = new LinearGradientBrush
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [new(Color.Parse("#314655"), 0), new(Color.Parse("#192B38"), .48), new(Color.Parse("#101D28"), 1)]
    };
    internal static readonly IBrush QueueFace = new LinearGradientBrush
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [new(Color.Parse("#FFDA62"), 0), new(Color.Parse("#FFB71A"), .26), new(Color.Parse("#E58C04"), 1)]
    };
    internal static readonly FuncControlTemplate<Button> ButtonTemplate = new((_, scope) =>
    {
        var presenter = new ContentPresenter
        {
            Name = "PART_ContentPresenter",
            [!ContentPresenter.ContentProperty] = new TemplateBinding(ContentControl.ContentProperty),
            [!ContentPresenter.BackgroundProperty] = new TemplateBinding(TemplatedControl.BackgroundProperty),
            [!ContentPresenter.BorderBrushProperty] = new TemplateBinding(TemplatedControl.BorderBrushProperty),
            [!ContentPresenter.BorderThicknessProperty] = new TemplateBinding(TemplatedControl.BorderThicknessProperty),
            [!ContentPresenter.CornerRadiusProperty] = new TemplateBinding(TemplatedControl.CornerRadiusProperty),
            [!ContentPresenter.PaddingProperty] = new TemplateBinding(TemplatedControl.PaddingProperty),
            [!ContentPresenter.HorizontalContentAlignmentProperty] = new TemplateBinding(ContentControl.HorizontalContentAlignmentProperty),
            [!ContentPresenter.VerticalContentAlignmentProperty] = new TemplateBinding(ContentControl.VerticalContentAlignmentProperty)
        };
        scope.Register(presenter.Name, presenter);
        return presenter;
    });

    private static readonly IBrush Face = new LinearGradientBrush
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
        GradientStops = [new(Color.Parse("#253440"), 0), new(Color.Parse("#131E28"), .22),
            new(Color.Parse("#101923"), .75), new(Color.Parse("#243340"), 1)]
    };
    private static readonly IBrush Well = new LinearGradientBrush
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
        GradientStops = [new(Color.Parse("#121E29"), 0), new(Color.Parse("#0C141D"), 1)]
    };
    private static readonly Pen Outer = new(new SolidColorBrush(Color.Parse("#3A4C59")), 1);
    private static readonly Pen Bevel = new(new SolidColorBrush(Color.Parse("#70818C")), .8);
    private static readonly Pen Edge = new(new SolidColorBrush(Color.Parse("#090F17")), 1.5);
    private static readonly Pen BrushMark = new(new SolidColorBrush(Color.Parse("#166E8394")), .65);
    private static readonly IBrush Rivet = new SolidColorBrush(Color.Parse("#22313D"));
    private static readonly IBrush Amber = new SolidColorBrush(Color.Parse("#EFA82C"));

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w < 28 || h < 28)
            return;
        context.DrawGeometry(Face, Outer, Plate(0, 0, w, h, 11));
        context.DrawGeometry(null, Bevel, Plate(3, 3, w - 6, h - 6, 9));
        var inset = Plate(7, 7, w - 14, h - 14, 7);
        context.DrawGeometry(Well, Edge, inset);
        for (int i = 0; i < 14; i++)
        {
            double x = 16 + i * (w - 35) / 14;
            context.DrawLine(BrushMark, new Point(x, 4 + i % 3), new Point(x + (i % 4 + 1) * 2, 4 + i % 3));
        }
        foreach (var point in new[] { new Point(10, 10), new Point(w - 10, 10),
            new Point(10, h - 10), new Point(w - 10, h - 10) })
        {
            context.DrawEllipse(Rivet, Bevel, point, 2.6, 2.6);
            context.DrawLine(Edge, new Point(point.X - 1, point.Y + 1), new Point(point.X + 1, point.Y - 1));
        }
        if (hazard)
            for (int i = 0; i < 7 && 21 + i * 18 + 15 < h; i++)
            {
                double y = 21 + i * 18;
                context.DrawGeometry(Amber, null, Polygon(new(w - 15, y + 7), new(w - 7, y),
                    new(w - 7, y + 8), new(w - 15, y + 15)));
            }
    }

    private static Geometry Plate(double x, double y, double w, double h, double cut) =>
        Polygon(new(x + cut, y), new(x + w - cut, y), new(x + w, y + cut), new(x + w, y + h - cut),
            new(x + w - cut, y + h), new(x + cut, y + h), new(x, y + h - cut), new(x, y + cut));

    private static Geometry Polygon(params Point[] points)
    {
        var geometry = new StreamGeometry();
        using var drawing = geometry.Open();
        drawing.BeginFigure(points[0], true);
        foreach (var point in points.Skip(1))
            drawing.LineTo(point);
        drawing.EndFigure(true);
        return geometry;
    }
}
