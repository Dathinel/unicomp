using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Views.Canvas.Logic;

/// <summary>Qué hace el ratón con la cámara del 3D mientras se mueve.</summary>
public enum CameraGesture
{
    None,
    Orbit,
    Pan,
}

/// <summary>
/// Traduce el ratón sobre el lienzo 3D a gestos de cámara, sin WinUI: el izquierdo orbita solo tras recorrer
/// <see cref="EditorSession.DragThreshold"/> (un clic con pulso no mueve la cámara); el derecho o el central desplazan
/// desde el primer píxel. Qué pasa con la pieza bajo el ratón lo decide <see cref="EditorSession"/>.
/// </summary>
public sealed class PointerGestures
{
    private Point2 _press;
    private Point2 _last;
    private bool _pressed;
    private bool _dragged;

    public void Press(Point2 at)
    {
        _press = _last = at;
        _pressed = true;
        _dragged = false;
    }

    /// <summary>Devuelve el gesto y el desplazamiento desde el último movimiento, en píxeles.</summary>
    public (CameraGesture Gesture, float Dx, float Dy) Move(Point2 at, bool left, bool right, bool middle)
    {
        float dx = at.X - _last.X, dy = at.Y - _last.Y;
        _last = at;
        if (!_pressed)
        {
            return (CameraGesture.None, dx, dy);
        }

        _dragged |= MathF.Abs(at.X - _press.X) + MathF.Abs(at.Y - _press.Y) > EditorSession.DragThreshold;
        if (right || middle)
        {
            return (CameraGesture.Pan, dx, dy);
        }

        return (left && _dragged ? CameraGesture.Orbit : CameraGesture.None, dx, dy);
    }

    /// <summary>Desde el último <see cref="Press"/> el ratón recorrió más que el umbral (un clic derecho con arrastre no abre menú).</summary>
    public bool Dragged => _dragged;

    public void Release() => _pressed = false;
}
