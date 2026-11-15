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
    /// <summary>Lo que se levantan los puntos de control de un Arco sin nada que esquivar: un cuarto de su largo, entre 1 y 3 cm. La curva sube tres cuartos de eso: un Dupont de 15 cm queda a 2,2 cm de la mesa, no a 4,5. Con algo que esquivar sube lo que haga falta, pero nunca pasa más de <see cref="MaxArcRise"/> por encima de lo más alto que cruza.</summary>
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

    /// <summary>Ruta con esa forma entre dos terminales que salen por su dirección, esquivando por arriba las cajas de <paramref name="obstacles"/> que cruza. De la caja en la que nace un extremo no cuenta el tramo que el cable recorre dentro hasta salir de ella; si vuelve a cruzarla (el borne de una fuente que mira hacia fuera con el destino al otro lado), sí. <paramref name="startReach"/> y <paramref name="endReach"/> es lo que le falta a un pin que sale de lado para dejar atrás su propia pieza: el cable sale recto esa distancia antes de doblar. Un Arco que para librar algo pegado a un extremo tendría que inflarse sale como poligonal: sube recto, cruza por encima y baja.</summary>
    public static WireRoute Build(WireShape shape, Vector3 start, Vector3 startDir, Vector3 end, Vector3 endDir, IReadOnlyList<Aabb> obstacles, float startReach = 0, float endReach = 0)
    {
        ArgumentNullException.ThrowIfNull(obstacles);
        // Con un extremo pegado a la pieza (hueco junto a un ESP32) la caja cuenta sin holgura: con ella el cable «nacería dentro»
        // y no la esquivaría, o tendría que subir en vertical desde el primer milímetro.
        var boxes = obstacles.Select(o => new Obstacle(o, ContainsXZ(o, start, Margin) || ContainsXZ(o, end, Margin) ? 0 : Margin, ContainsXZ(o, start, 0), ContainsXZ(o, end, 0))).ToList();
        Vector3 outA = Horizontal(startDir), outB = Horizontal(endDir);
        var a = start + outA * (startReach + Exit);
        var b = end + outB * (endReach + Exit);
        float?[] Tops(Vector3[] samples, bool born = true) => TopsOver(samples, boxes, born, start, outA, end, outB);
        switch (shape)
        {
            case WireShape.Bridge:
            {
                float h = MathF.Max(start.Y, end.Y) + BridgeHeight;
                foreach (var top in Tops(Line(a, b)[1..^1]))
                    if (top is { } t) h = MathF.Max(h, t);
                return new WireRoute(shape, Dedupe([start, a, new Vector3(a.X, h, a.Z), new Vector3(b.X, h, b.Z), b, end]));
            }
            case WireShape.Straight:
            {
                var a1 = a + Vector3.Up * Exit;
                var b1 = b + Vector3.Up * Exit;
                float h = float.NegativeInfinity;
                foreach (var top in Tops(Line(a1, b1)))
                    if (top is { } t) h = MathF.Max(h, t);
                var a2 = new Vector3(a1.X, MathF.Max(a1.Y, h), a1.Z);
                var b2 = new Vector3(b1.X, MathF.Max(b1.Y, h), b1.Z);
                return new WireRoute(shape, Dedupe([start, a, a1, a2, b2, b1, b, end]));
            }
            default:
            {
                // y(t) = base(t) + 3·rise·t·(1-t): la subida necesaria sobre cada caja sale de la base, que no depende de rise.
                float rise = Math.Clamp((end - start).Length * ArcRise, MinArcRise, MaxArcRise);
                var curve = new Vector3[Samples + 1];
                for (var i = 0; i <= Samples; i++) curve[i] = Bezier(start, a, b, end, i / (float)Samples);
                var tops = Tops(curve);
                float highest = float.NegativeInfinity;
                for (var i = 1; i < Samples; i++)
                {
                    if (tops[i] is not { } top) continue;
                    float t = i / (float)Samples;
                    rise = MathF.Max(rise, (top - curve[i].Y) / (3 * t * (1 - t)));
                    highest = MathF.Max(highest, top);
                }
                // La curva sube tres cuartos de rise. Si lo que hay que librar está pegado a un extremo, la fórmula la dispara a decenas de centímetros.
                if (float.IsNegativeInfinity(highest) || MathF.Max(start.Y, end.Y) + 0.75f * rise <= highest + MaxArcRise)
                    return new WireRoute(shape, [start, a + Vector3.Up * rise, b + Vector3.Up * rise, end]);
                float h = MathF.Max(a.Y, b.Y) + Exit;
                foreach (var top in Tops(Line(a, b), born: false))
                    if (top is { } t) h = MathF.Max(h, t);
                return new WireRoute(WireShape.Straight, Dedupe([start, a, new Vector3(a.X, h, a.Z), new Vector3(b.X, h, b.Z), b, end]));
            }
        }
    }

    /// <summary>Caja de una pieza con la holgura con que cuenta y si alguno de los extremos del cable nace dentro de ella.</summary>
    private readonly record struct Obstacle(Aabb Box, float Margin, bool OwnsStart, bool OwnsEnd);

    private static Vector3[] Line(Vector3 a, Vector3 b)
    {
        var points = new Vector3[Samples + 1];
        for (var i = 0; i <= Samples; i++) points[i] = Lerp(a, b, i / (float)Samples);
        return points;
    }

    /// <summary>Altura a la que debe pasar el cable en cada muestra, o null donde no sobrevuela ninguna caja. Con <paramref name="born"/>, de la caja en la que nace un extremo se perdona el tramo seguido que la curva recorre dentro desde ese extremo, mientras vaya por delante del pin (si sale de lado): por detrás ya está cruzando su propia pieza.</summary>
    private static float?[] TopsOver(Vector3[] samples, List<Obstacle> boxes, bool born, Vector3 start, Vector3 outA, Vector3 end, Vector3 outB)
    {
        var tops = new float?[samples.Length];
        foreach (var box in boxes)
        {
            bool Inside(Vector3 p) => ContainsXZ(box.Box, p, box.Margin);
            int first = 0, last = samples.Length - 1;
            if (born && box.OwnsStart)
                while (first <= last && Inside(samples[first]) && Ahead(samples[first], start, outA)) first++;
            if (born && box.OwnsEnd)
                while (last >= first && Inside(samples[last]) && Ahead(samples[last], end, outB)) last--;
            for (var i = first; i <= last; i++)
                if (Inside(samples[i])) tops[i] = MathF.Max(tops[i] ?? float.NegativeInfinity, box.Box.Max.Y + Clearance);
        }
        return tops;
    }

    private static bool Ahead(Vector3 p, Vector3 from, Vector3 direction) => (p.X - from.X) * direction.X + (p.Z - from.Z) * direction.Z >= -Margin;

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

    private static List<Vector3> Dedupe(IEnumerable<Vector3> points)
    {
        var list = new List<Vector3>();
        foreach (var p in points)
            if (list.Count == 0 || (p - list[^1]).Length > 1e-7f) list.Add(p);
        return list;
    }
}
