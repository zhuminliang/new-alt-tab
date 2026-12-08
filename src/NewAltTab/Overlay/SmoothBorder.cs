using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NewAltTab.Overlay;

internal sealed class SmoothBorder : Border
{
    internal SmoothBorder()
    {
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var thickness = BorderThickness.Left;
        var inset = thickness / 2;
        var bounds = new Rect(inset, inset,
            Math.Max(0, ActualWidth - thickness), Math.Max(0, ActualHeight - thickness));
        var radius = Math.Max(0, CornerRadius.TopLeft - inset);
        var pen = thickness > 0 ? new Pen(BorderBrush, thickness) : null;
        drawingContext.DrawRoundedRectangle(Background, pen, bounds, radius, radius);
    }
}
