using Unicomp.Core.Geometry;

namespace Unicomp.Core.Layout3D;

/// <summary>Bezier cúbica que sale por la dirección de cada pin; largo estimado para la lista de materiales.</summary>
public sealed record WireRoute(Vector3 Start, Vector3 StartDirection, Vector3 End, Vector3 EndDirection, float Rise)
{
    public Vector3 P1 => Start + StartDirection * Rise;
    public Vector3 P2 => End + EndDirection * Rise;

    public Vector3 At(float t)
    {
        var u = 1 - t;
        return Start * (u * u * u) + P1 * (3 * u * u * t) + P2 * (3 * u * t * t) + End * (t * t * t);
    }

    /// <summary>Largo por 32 tramos rectos, de sobra para cables de centímetros.</summary>
    public float Length
    {
        get
        {
            var total = 0f;
            var prev = Start;
            for (var i = 1; i <= 32; i++) { var p = At(i / 32f); total += (p - prev).Length; prev = p; }
            return total;
        }
    }
}
