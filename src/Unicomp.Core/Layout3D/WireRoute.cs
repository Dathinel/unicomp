using Unicomp.Core.Geometry;

namespace Unicomp.Core.Layout3D;

/// <summary>Trazado de un cable: Arco (curva que sube por el pin), Puente (jumper rígido pegado a la placa, esquinas en ángulo recto) y Recto (Dupont tirante pin a pin).</summary>
public enum WireShape { Arc, Bridge, Straight }

/// <summary>
/// Curva de un cable. Arco es una bezier cúbica por sus 4 puntos; Puente y Recto, una poligonal. Nunca baja de la superficie ni
/// del plano del pin del que sale (los puntos de control quedan por encima), y pasa a <see cref="Clearance"/> por encima del
/// cuerpo más alto que sobrevuela.
/// </summary>
public sealed record WireRoute(WireShape Shape, IReadOnlyList<Vector3> Points)
{
    /// <summary>Lo que el cable deja sobre el cuerpo más alto que cruza.</summary>
    public const float Clearance = 0.003f;
    /// <summary>Lo que sale recto de un pin antes de doblar (Recto) o de lado (Arco).</summary>
    private const float Exit = 0.003f;
    private const float BridgeHeight = 0.002f;
    /// <summary>Lo que se levantan los puntos de control de un Arco sin nada que esquivar: un cuarto de su largo, entre 1 y 3 cm. La curva sube tres cuartos de eso: un Dupont de 15 cm queda a 2,2 cm de la mesa, no a 4,5.</summary>
    public const float ArcRise = 0.25f, MinArcRise = 0.01f, MaxArcRise = 0.03f;
    // Radio del tubo más holgura: la caja de cada pieza se ensancha esto al comprobar si el cable la cruza.
    private const float Margin = 0.0015f;
    private const int Samples = 96;

    public Vector3 Start => Points[0];
    public Vector3 End => Points[^1];

    /// <summary>Nombre en español de cada forma (menús, inspector).</summary>
    public static string Display(WireShape shape) => shape switch
    {
        WireShape.Bridge => "puente",
        WireShape.Straight => "recto",
        _ => "arco",
    };

    /// <summary>Ruta con esa forma entre dos terminales que salen por su dirección, esquivando por arriba las cajas de <paramref name="obstacles"/> que cruza (las que contienen un extremo no cuentan: el cable nace ahí).</summary>
    public static WireRoute Build(WireShape shape, Vector3 start, Vector3 startDir, Vector3 end, Vector3 endDir, IReadOnlyList<Aabb> obstacles)
    {
        ArgumentNullException.ThrowIfNull(obstacles);
        // Con un extremo pegado a la pieza (hueco junto a un ESP32) la caja cuenta sin holgura: con ella el cable «nacería dentro»
        // y no la esquivaría, o tendría que subir en vertical desde el primer milímetro.
        var boxes = obstacles.Where(o => !ContainsXZ(o, start, 0) && !ContainsXZ(o, end, 0))
            .Select(o => (o, ContainsXZ(o, start, Margin) || ContainsXZ(o, end, Margin) ? 0 : Margin)).ToList();
        switch (shape)
        {
            case WireShape.Bridge:
            {
                var a = start + Horizontal(startDir) * Exit;
                var b = end + Horizontal(endDir) * Exit;
                float h = MathF.Max(start.Y, end.Y) + BridgeHeight;
                for (var i = 1; i < Samples; i++)
                    if (TopOver(Lerp(a, b, i / (float)Samples), boxes) is { } top) h = MathF.Max(h, top);
                return new WireRoute(shape, Dedupe([start, a, new Vector3(a.X, h, a.Z), new Vector3(b.X, h, b.Z), b, end]));
            }
            case WireShape.Straight:
            {
                var a = start + (Horizontal(startDir) + Vector3.Up) * Exit;
                var b = end + (Horizontal(endDir) + Vector3.Up) * Exit;
                float h = float.NegativeInfinity;
                for (var i = 0; i <= Samples; i++)
                    if (TopOver(Lerp(a, b, i / (float)Samples), boxes) is { } top) h = MathF.Max(h, top);
                var a2 = new Vector3(a.X, MathF.Max(a.Y, h), a.Z);
                var b2 = new Vector3(b.X, MathF.Max(b.Y, h), b.Z);
                return new WireRoute(shape, Dedupe([start, a, a2, b2, b, end]));
            }
            default:
            {
                // y(t) = base(t) + 3·rise·t·(1-t): la subida necesaria sobre cada caja sale de la base, que no depende de rise.
                var p1 = start + Horizontal(startDir) * Exit;
                var p2 = end + Horizontal(endDir) * Exit;
                float rise = Math.Clamp((end - start).Length * ArcRise, MinArcRise, MaxArcRise);
                for (var i = 1; i < Samples; i++)
                {
                    float t = i / (float)Samples, u = 1 - t;
                    var basePoint = Bezier(start, p1, p2, end, t);
                    if (TopOver(basePoint, boxes) is { } top) rise = MathF.Max(rise, (top - basePoint.Y) / (3 * t * u));
                }
                return new WireRoute(shape, [start, p1 + Vector3.Up * rise, p2 + Vector3.Up * rise, end]);
            }
        }
    }

    public Vector3 At(float t)
    {
        t = Math.Clamp(t, 0, 1);
        if (Shape == WireShape.Arc) return Bezier(Points[0], Points[1], Points[2], Points[3], t);
        float target = t * Length, walked = 0;
        for (var i = 1; i < Points.Count; i++)
        {
            float segment = (Points[i] - Points[i - 1]).Length;
            if (walked + segment >= target && segment > 0) return Lerp(Points[i - 1], Points[i], (target - walked) / segment);
            walked += segment;
        }
        return End;
    }

    /// <summary>Puntos donde apoyar los anillos del tubo: el Arco muestreado uniforme (32 tramos de sobra para centímetros), las poligonales en sus vértices para que las esquinas queden en ángulo.</summary>
    public IReadOnlyList<Vector3> Sample(int segments)
    {
        if (Shape != WireShape.Arc) return Points;
        var points = new Vector3[segments + 1];
        for (var i = 0; i <= segments; i++) points[i] = At(i / (float)segments);
        return points;
    }

    public float Length
    {
        get
        {
            var total = 0f;
            var samples = Shape == WireShape.Arc ? Sample(32) : Points;
            for (var i = 1; i < samples.Count; i++) total += (samples[i] - samples[i - 1]).Length;
            return total;
        }
    }

    private static Vector3 Bezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        var u = 1 - t;
        return p0 * (u * u * u) + p1 * (3 * u * u * t) + p2 * (3 * u * t * t) + p3 * (t * t * t);
    }

    private static Vector3 Lerp(Vector3 a, Vector3 b, float t) => a + (b - a) * t;

    private static Vector3 Horizontal(Vector3 v) => new(v.X, 0, v.Z);

    private static bool ContainsXZ(Aabb box, Vector3 p, float margin) =>
        p.X >= box.Min.X - margin && p.X <= box.Max.X + margin && p.Z >= box.Min.Z - margin && p.Z <= box.Max.Z + margin;

    /// <summary>Altura a la que debe pasar el cable sobre ese punto, o null si no sobrevuela ninguna caja.</summary>
    private static float? TopOver(Vector3 p, List<(Aabb Box, float Margin)> boxes)
    {
        float? top = null;
        foreach (var (box, margin) in boxes)
            if (ContainsXZ(box, p, margin)) top = MathF.Max(top ?? float.NegativeInfinity, box.Max.Y + Clearance);
        return top;
    }

    private static List<Vector3> Dedupe(IEnumerable<Vector3> points)
    {
        var list = new List<Vector3>();
        foreach (var p in points)
            if (list.Count == 0 || (p - list[^1]).Length > 1e-7f) list.Add(p);
        return list;
    }
}
