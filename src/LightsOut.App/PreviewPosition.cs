using LightsOut.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using global::Windows.Foundation;

namespace LightsOut.App;

public sealed partial class MainWindow
{
    private Pointer? dragPointer;
    private Point pressPoint;
    private double startLeft, startTop;
    private bool moved;

    private void UpdateAlignmentButtons()
    {
        for (var i = 0; i < positions.Length; i++)
            positions[i].IsChecked = freePosition == null && i == (int)alignment;
    }

    private void PlacePreview(PixelRect bounds, LayoutPlan plan, double scale)
    {
        var area = plan.ClientArea;
        var left = area.X - bounds.X;
        var top = area.Y - bounds.Y;
        Canvas.SetLeft(GameArea, left * scale);
        Canvas.SetTop(GameArea, top * scale);
        var cm = plan.EstimatedWidthCm / area.Width;
        var travelX = bounds.Width - area.Width;
        var travelY = bounds.Height - area.Height;
        SizeDiagram.SetPosition(travelX > 0 ? (double)left / travelX : .5,
            travelY > 0 ? (double)top / travelY : .5);
        BlackMargins.Text = $"黑边（cm）  上 {top * cm:0.#}  ·  下 {(bounds.Bottom - area.Bottom) * cm:0.#}" +
            $"  ·  左 {left * cm:0.#}  ·  右 {(bounds.Right - area.Right) * cm:0.#}";
        PositionSummary.Text = freePosition.HasValue ? "自由位置" : PositionNames[(int)alignment];
    }

    private void PreviewPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(PanelCanvas);
        if (dragPointer != null || !PanelCanvas.IsHitTestVisible || !point.Properties.IsLeftButtonPressed ||
            !PanelCanvas.CapturePointer(e.Pointer)) return;

        dragPointer = e.Pointer;
        pressPoint = point.Position;
        startLeft = Canvas.GetLeft(GameArea);
        startTop = Canvas.GetTop(GameArea);
        moved = false;
        SizeDiagram.SetDragging(true);
        e.Handled = true;
    }

    private void PreviewPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != dragPointer?.PointerId) return;
        MovePreview(e.GetCurrentPoint(PanelCanvas).Position);
        e.Handled = true;
    }

    private void MovePreview(Point pointer)
    {
        if (request is not { } layout || Monitor is not { } monitor || busy || active != null || pending.HasValue) return;
        var travelX = PanelCanvas.Width - GameArea.Width;
        var travelY = PanelCanvas.Height - GameArea.Height;
        var dx = travelX > 0 ? pointer.X - pressPoint.X : 0;
        var dy = travelY > 0 ? pointer.Y - pressPoint.Y : 0;
        if (!moved && dx * dx + dy * dy < 2.25) return;
        moved = true;

        // Remember the alignment of a filled axis for a later change in display or preset size.
        var x = travelX > 0 ? Math.Clamp((startLeft + dx) / travelX, 0, 1)
            : freePosition?.X ?? (int)alignment % 3 / 2d;
        var y = travelY > 0 ? Math.Clamp((startTop + dy) / travelY, 0, 1)
            : freePosition?.Y ?? (int)alignment / 3 / 2d;
        var next = new RelativePosition(x, y);
        if (next == freePosition) return;
        var candidate = layout with { Position = next };
        var plan = LayoutCalculator.Calculate(monitor.Bounds, candidate);
        var wasAligned = freePosition == null;
        freePosition = next;
        request = candidate;
        if (wasAligned) UpdateAlignmentButtons();
        PlacePreview(monitor.Bounds, plan, PanelCanvas.Width / monitor.Bounds.Width);
    }

    private void PreviewPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != dragPointer?.PointerId) return;
        MovePreview(e.GetCurrentPoint(PanelCanvas).Position);
        EndPreviewDrag();
        e.Handled = true;
    }

    private void PreviewPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId == dragPointer?.PointerId) EndPreviewDrag();
    }

    private void PreviewCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerId != dragPointer?.PointerId) return;
        dragPointer = null;
        SizeDiagram.SetDragging(false);
    }

    private void EndPreviewDrag()
    {
        if (dragPointer is not { } pointer) return;
        dragPointer = null;
        PanelCanvas.ReleasePointerCapture(pointer);
        SizeDiagram.SetDragging(false);
    }
}
