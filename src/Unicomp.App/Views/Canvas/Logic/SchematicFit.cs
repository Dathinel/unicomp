namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>
/// Encuadre del esquema sin WinUI: el zoom (píxeles por unidad de rejilla) y el desplazamiento que centran una caja de
/// rejilla en el visor. Nunca amplía más que el zoom de fábrica, así un circuito pequeño se centra sin crecer.
/// </summary>
public static class SchematicFit
{
    public const float DefaultZoom = 24;
    public const float MinZoom = 6;
    public const float MaxZoom = 120;

    /// <summary>Unidades de rejilla libres alrededor del circuito.</summary>
    public const float Margin = 2;

    public static (float Zoom, float PanX, float PanY) Compute(float minX, float minY, float maxX, float maxY, float width, float height)
    {
        float w = maxX - minX + 2 * Margin, h = maxY - minY + 2 * Margin;
        float zoom = Math.Clamp(MathF.Min(width / w, height / h), MinZoom, DefaultZoom);
        return (zoom, (width - (minX + maxX) * zoom) / 2, (height - (minY + maxY) * zoom) / 2);
    }

    /// <summary>Zoom por <paramref name="factor"/> (rueda, +/−, Ctrl+0) dejando quieto el punto del visor (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static (float Zoom, float PanX, float PanY) ZoomAt(float zoom, float panX, float panY, float factor, float x, float y)
    {
        float next = Math.Clamp(zoom * factor, MinZoom, MaxZoom), k = next / zoom;
        return (next, x - (x - panX) * k, y - (y - panY) * k);
    }
}
