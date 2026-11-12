using Unicomp.Core.Geometry;

namespace Unicomp.App.Views.Canvas.Logic;

public static class HoverTipLayout
{
    public static Point2 Place(Point2 cursor, Point2 size, Point2 viewport)
    {
        const float gap = 12;
        float x = cursor.X + gap, y = cursor.Y + gap;
        if (x + size.X > viewport.X) x = cursor.X - gap - size.X;
        if (y + size.Y > viewport.Y) y = cursor.Y - gap - size.Y;
        return new Point2(Math.Clamp(x, 0, Math.Max(0, viewport.X - size.X)), Math.Clamp(y, 0, Math.Max(0, viewport.Y - size.Y)));
    }
}
