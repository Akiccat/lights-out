using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using global::Windows.Foundation;
using XamlPath = Microsoft.UI.Xaml.Shapes.Path;

namespace LightsOut.App;

// A backdrop with zero curvature at each straight-to-corner join (G2).
// Both cubic controls meet at the virtual square corner so the first
// and second derivatives at each endpoint lie along the adjoining edge.
public sealed class PanelContour : Panel
{
    private readonly XamlPath outline = new() { StrokeThickness = 1 };
    private Size drawnSize;
    private double shoulder = 36;

    public PanelContour()
    {
        IsHitTestVisible = false;
        Children.Add(outline);
    }

    public Brush Face { get => outline.Fill; set => outline.Fill = value; }
    public Brush Rim { get => outline.Stroke; set => outline.Stroke = value; }
    public double Shoulder
    {
        get => shoulder;
        set { shoulder = value; drawnSize = default; InvalidateArrange(); }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        outline.Measure(availableSize);
        return default; // The content beside this backdrop determines the plate's size.
    }

    protected override Size ArrangeOverride(Size size)
    {
        if (size.Width > 1 && size.Height > 1 && !size.Equals(drawnSize))
        {
            double l = .5, t = .5, r = size.Width - .5, b = size.Height - .5;
            double s = Math.Min(shoulder, Math.Min(r - l, b - t) / 2);
            var figure = new PathFigure { StartPoint = new(l + s, t), IsClosed = true, IsFilled = true };
            void Line(double x, double y) => figure.Segments.Add(new LineSegment { Point = new(x, y) });
            void Corner(double x, double y, double endX, double endY) => figure.Segments.Add(
                new BezierSegment { Point1 = new(x, y), Point2 = new(x, y), Point3 = new(endX, endY) });
            Line(r - s, t); Corner(r, t, r, t + s);
            Line(r, b - s); Corner(r, b, r - s, b);
            Line(l + s, b); Corner(l, b, l, b - s);
            Line(l, t + s); Corner(l, t, l + s, t);
            var contour = new PathGeometry();
            contour.Figures.Add(figure);
            outline.Data = contour;
            drawnSize = size;
        }
        outline.Arrange(new Rect(0, 0, size.Width, size.Height));
        return size;
    }
}
