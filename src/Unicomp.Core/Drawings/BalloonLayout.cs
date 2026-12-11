// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Drawings;

/// <summary>
/// Una marca de referencia ya colocada (ISO 6433): sus números (varios en una pila: tornillo, arandela y tuerca de una unión), el
/// centro de cada círculo, dónde sale la línea de referencia del primero (<see cref="Edge"/>) y dónde toca la pieza (<see cref="Target"/>):
/// con punto dentro de la pieza o, si es diminuta, con flecha en su contorno (<see cref="Arrow"/>).
/// </summary>
public sealed record Balloon(IReadOnlyList<int> Numbers, IReadOnlyList<Pt> Centers, Pt Edge, Pt Target, bool Arrow)
{
    /// <summary>Las piezas a las que puede señalar (dueños del <see cref="PickBuffer"/>): lo que comprueban las pruebas.</summary>
    internal IReadOnlyList<int> Owners { get; init; } = [];
}

/// <summary>Lo que se marca: los números de la pila y las piezas a las que puede señalar (dueños del <see cref="PickBuffer"/>).</summary>
internal sealed record BalloonMark(IReadOnlyList<int> Numbers, IReadOnlyList<int> Owners);

/// <summary>Una marca que no se pudo poner bien: tapada del todo en la vista (sin marca) o sin sitio libre (pisa algo).</summary>
internal sealed record BalloonProblem(BalloonMark Mark, bool Hidden);

/// <summary>
/// Qué pieza se ve en cada punto del papel: un z-buffer de 0,3 mm con el dueño (índice de la pieza) de lo más cercano. De ahí salen la
/// distancia de cada punto a lo dibujado más cercano (un círculo no pisa nada) y, en cada pieza, la distancia al borde de lo que se ve de
/// ella (el punto de la línea de referencia cae bien dentro y una pieza demasiado fina lleva flecha).
/// </summary>
internal sealed class PickBuffer
{
    public const double Pixel = 0.3;
    private readonly float[] _depth;
    private readonly bool[] _line;
    private float[] _free = [], _inside = [];

    public PickBuffer(double x0, double y0, double x1, double y1)
    {
        (X0, Y0) = (x0, y0);
        W = Math.Max(1, (int)Math.Ceiling((x1 - x0) / Pixel));
        H = Math.Max(1, (int)Math.Ceiling((y1 - y0) / Pixel));
        Owner = new int[W * H];
        Array.Fill(Owner, -1);
        _depth = new float[W * H];
        Array.Fill(_depth, float.NegativeInfinity);
        _line = new bool[W * H];
    }

    public double X0 { get; }
    public double Y0 { get; }
    public int W { get; }
    public int H { get; }
    public int[] Owner { get; }

    public Pt At(int i) => new(X0 + (i % W + 0.5) * Pixel, Y0 + (i / W + 0.5) * Pixel);

    private int Index(Pt p)
    {
        int x = (int)Math.Floor((p.X - X0) / Pixel), y = (int)Math.Floor((p.Y - Y0) / Pixel);
        return x < 0 || y < 0 || x >= W || y >= H ? -1 : y * W + x;
    }

    public int OwnerAt(Pt p) => Index(p) is var i and >= 0 ? Owner[i] : -1;

    /// <summary>Distancia (mm) a lo dibujado más cercano; fuera del búfer (que abarca todo lo dibujado), lo que haya hasta su borde.</summary>
    public double FreeAt(Pt p)
    {
        if (Index(p) is var i and >= 0) return _free[i];
        double dx = Math.Max(Math.Max(X0 - p.X, p.X - (X0 + W * Pixel)), 0), dy = Math.Max(Math.Max(Y0 - p.Y, p.Y - (Y0 + H * Pixel)), 0);
        int x = Math.Clamp((int)Math.Floor((p.X - X0) / Pixel), 0, W - 1), y = Math.Clamp((int)Math.Floor((p.Y - Y0) / Pixel), 0, H - 1);
        return _free[y * W + x] + Math.Sqrt(dx * dx + dy * dy);
    }

    public double InsideAt(int i) => _inside[i];

    /// <summary>Un triángulo en el papel con su profundidad (mayor, más cerca) en cada vértice.</summary>
    public void Triangle(Pt a, double za, Pt b, double zb, Pt c, double zc, int owner)
    {
        double ax = (a.X - X0) / Pixel, ay = (a.Y - Y0) / Pixel, bx = (b.X - X0) / Pixel, by = (b.Y - Y0) / Pixel, cx = (c.X - X0) / Pixel, cy = (c.Y - Y0) / Pixel;
        double area = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
        if (Math.Abs(area) < 1e-12) return;
        int minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, Math.Min(bx, cx)))), maxX = Math.Min(W - 1, (int)Math.Ceiling(Math.Max(ax, Math.Max(bx, cx))));
        int minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, Math.Min(by, cy)))), maxY = Math.Min(H - 1, (int)Math.Ceiling(Math.Max(ay, Math.Max(by, cy))));
        double inv = 1 / area;
        for (int y = minY; y <= maxY; y++)
        {
            double sy = y + 0.5;
            for (int x = minX; x <= maxX; x++)
            {
                double sx = x + 0.5;
                double w0 = ((bx - sx) * (cy - sy) - (by - sy) * (cx - sx)) * inv;
                double w1 = ((cx - sx) * (ay - sy) - (cy - sy) * (ax - sx)) * inv;
                double w2 = 1 - w0 - w1;
                if (w0 < -1e-9 || w1 < -1e-9 || w2 < -1e-9) continue;
                float z = (float)(w0 * za + w1 * zb + w2 * zc);
                int i = y * W + x;
                if (z > _depth[i]) (_depth[i], Owner[i]) = (z, owner);
            }
        }
    }

    /// <summary>Una línea que no es de ninguna pieza (las trayectorias): ningún círculo la pisa.</summary>
    public void Segment(Pt a, Pt b)
    {
        double len = (b - a).Length;
        int n = Math.Max(1, (int)Math.Ceiling(len / (Pixel / 2)));
        for (int k = 0; k <= n; k++)
            if (Index(a + (b - a) * ((double)k / n)) is var i and >= 0) _line[i] = true;
    }

    /// <summary>Las dos distancias, por chaflán 1–√2 en dos pasadas.</summary>
    public void Finish()
    {
        _free = Distance(i => Owner[i] >= 0 || _line[i]);
        _inside = Distance(i =>
        {
            int o = Owner[i];
            if (o < 0) return true;
            int x = i % W, y = i / W;
            return x == 0 || y == 0 || x == W - 1 || y == H - 1 || Owner[i - 1] != o || Owner[i + 1] != o || Owner[i - W] != o || Owner[i + W] != o;
        });
    }

    private float[] Distance(Func<int, bool> seed)
    {
        const float D = 1, Dd = 1.41421356f;
        var d = new float[W * H];
        for (int i = 0; i < d.Length; i++) d[i] = seed(i) ? 0 : float.MaxValue / 4;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                float v = d[i];
                if (x > 0) v = Math.Min(v, d[i - 1] + D);
                if (y > 0)
                {
                    v = Math.Min(v, d[i - W] + D);
                    if (x > 0) v = Math.Min(v, d[i - W - 1] + Dd);
                    if (x < W - 1) v = Math.Min(v, d[i - W + 1] + Dd);
                }
                d[i] = v;
            }
        for (int y = H - 1; y >= 0; y--)
            for (int x = W - 1; x >= 0; x--)
            {
                int i = y * W + x;
                float v = d[i];
                if (x < W - 1) v = Math.Min(v, d[i + 1] + D);
                if (y < H - 1)
                {
                    v = Math.Min(v, d[i + W] + D);
                    if (x < W - 1) v = Math.Min(v, d[i + W + 1] + Dd);
                    if (x > 0) v = Math.Min(v, d[i + W - 1] + Dd);
                }
                d[i] = v;
            }
        for (int i = 0; i < d.Length; i++) d[i] *= (float)Pixel;
        return d;
    }
}

/// <summary>
/// Colocación de las marcas de referencia (ISO 6433) cerca de su pieza, como las deja a mano un delineante o la colocación de SolidWorks
/// retocada: cada marca prueba círculos en el hueco libre alrededor de los puntos de su pieza que se ven (24 direcciones, a 3–60 mm) y
/// se queda con la línea de referencia más corta que no pase por encima de otras piezas, sin pisar nada dibujado ni otra marca y sin
/// cruzar ninguna otra línea de referencia. Se colocan primero las de las zonas más apretadas y luego se repasan una a una por si ya
/// cabe una más corta. Las pilas (tornillo, arandela, tuerca) son círculos tocándose en fila o en columna con una sola línea.
/// </summary>
internal static class BalloonLayout
{
    /// <summary>Hasta dónde se busca sitio para una marca desde su pieza (mm), si no hay que ir más lejos.</summary>
    public const double Reach = 60;
    private const double R = AssemblyDrawing.BalloonRadius, Clear = 1, LeaderGap = 0.8, MinLeader = 3, Step = 2.5;
    /// <summary>Distancia mínima entre los finales de dos líneas de referencia (mm): más cerca no se sabe cuál es cuál.</summary>
    public const double TargetGap = 3;
    /// <summary>Lo que se mueve como mucho una marca para alinearla con su vecina (mm).</summary>
    private const double AlignBy = 3;
    private const int Angles = 24, PerRay = 6, Kept = 6000, UnblockTries = 100;

    private sealed record Candidate(Pt[] Circles, Pt Edge, Pt Target, double Cost);

    /// <summary>
    /// Coloca las marcas. Las de piezas tapadas del todo en esta vista no se ponen (una flecha a su sitio caería sobre la pieza que las
    /// tapa: en SolidWorks irían en otra vista) y salen en <paramref name="problems"/>, igual que las que no encontraron sitio libre.
    /// </summary>
    public static List<Balloon> Place(PickBuffer buffer, IReadOnlyList<BalloonMark> marks, (double X0, double Y0, double X1, double Y1) region, Pt viewCenter, List<BalloonProblem> problems)
    {
        var pixels = new List<int>[marks.SelectMany(m => m.Owners).DefaultIfEmpty(-1).Max() + 1];
        for (int o = 0; o < pixels.Length; o++) pixels[o] = [];
        for (int i = 0; i < buffer.Owner.Length; i++)
            if (buffer.Owner[i] is var o and >= 0 && o < pixels.Length) pixels[o].Add(i);

        var arrow = new bool[marks.Count];
        var candidates = new List<Candidate>[marks.Count];
        var anchors = new List<Pt>[marks.Count];
        var live = new List<int>();
        for (int m = 0; m < marks.Count; m++)
        {
            (anchors[m], arrow[m]) = Anchors(buffer, marks[m], pixels);
            if (anchors[m].Count == 0)
            {
                problems.Add(new BalloonProblem(marks[m], true));
                continue;
            }
            live.Add(m);
            candidates[m] = Candidates(buffer, marks[m], anchors[m], arrow[m], region, viewCenter, Reach, Angles, Clear + R);
        }

        // Primero las de las zonas apretadas (más anclas ajenas a menos de 25 mm) y, entre ellas, las que tienen menos sitios.
        var order = live
            .OrderByDescending(m => live.Count(o => o != m && (anchors[o][0] - anchors[m][0]).Length < 25))
            .ThenBy(m => candidates[m].Count).ToList();
        var chosen = new Candidate?[marks.Count];
        foreach (int m in order) chosen[m] = Best(m) ?? Fallback(m);
        // Lo que se quedó sin sitio (una pieza diminuta junto al final de otra línea): se aparta la única marca que estorba, si ella cabe en otro lado.
        for (int round = 0; round < 3; round++)
            foreach (int m in order)
                if (!Fits(chosen[m]!, m)) Unblock(m);
        for (int pass = 0; pass < 4; pass++)
        {
            bool changed = false;
            foreach (int m in order)
            {
                var now = chosen[m]!;
                bool fits = Fits(now, m);
                chosen[m] = null;
                var better = Best(m);
                chosen[m] = better is not null && (!fits || better.Cost < now.Cost - 1e-6) ? better : now;
                changed |= !ReferenceEquals(chosen[m], now);
            }
            if (!changed) break;
        }
        Align();
        foreach (int m in order)
            if (!Fits(chosen[m]!, m) || chosen[m]!.Circles.Any(c => buffer.FreeAt(c) < R + Clear - 1e-6)) problems.Add(new BalloonProblem(marks[m], false));
        return [.. live.Select(m => new Balloon(marks[m].Numbers, chosen[m]!.Circles, chosen[m]!.Edge, chosen[m]!.Target, arrow[m]) { Owners = marks[m].Owners })];

        Candidate? Best(int m) => candidates[m].FirstOrDefault(c => Fits(c, m));
        bool Fits(Candidate c, int m)
        {
            for (int o = 0; o < chosen.Length; o++)
                if (o != m && chosen[o] is { } other && !Compatible(c, other)) return false;
            return true;
        }
        // Sin sitio cerca: más lejos y en más direcciones; si ni así, la mejor aunque pise algo (sale como problema: el plano lo avisa).
        Candidate Fallback(int m)
        {
            double far = Math.Max(region.X1 - region.X0, region.Y1 - region.Y0);
            var wide = Candidates(buffer, marks[m], anchors[m], arrow[m], region, viewCenter, far, 2 * Angles, R + Clear);
            return wide.FirstOrDefault(c => Fits(c, m))
                ?? Candidates(buffer, marks[m], anchors[m], arrow[m], region, viewCenter, far, 2 * Angles, R / 2).FirstOrDefault(c => Fits(c, m))
                ?? candidates[m].FirstOrDefault() ?? wide.FirstOrDefault()
                ?? new Candidate([anchors[m][0] + new Pt(R + 8, R + 8)], anchors[m][0] + new Pt(R + 8, R + 8) - new Pt(1, 1).Unit * R, anchors[m][0], double.MaxValue);
        }
        void Unblock(int m)
        {
            int tries = 0;
            foreach (var c in candidates[m])
            {
                int blocker = -1, count = 0;
                foreach (int o in order)
                    if (o != m && chosen[o] is { } x && !Compatible(c, x) && ++count == 1) blocker = o;
                if (count != 1) continue;
                if (++tries > UnblockTries) return;
                var (mine, theirs) = (chosen[m], chosen[blocker]);
                (chosen[m], chosen[blocker]) = (c, null);
                if (Best(blocker) is { } moved)
                {
                    chosen[blocker] = moved;
                    return;
                }
                (chosen[m], chosen[blocker]) = (mine, theirs);
            }
        }
        // ISO 6433: las marcas vecinas, en fila o en columna cuando basta moverlas menos de 3 mm sin pisar nada ni cruzar otra línea.
        void Align()
        {
            for (int pass = 0; pass < 2; pass++)
                foreach (int m in order)
                    foreach (int o in order)
                    {
                        if (o == m) continue;
                        var (cm, co) = (chosen[m]!.Circles[0], chosen[o]!.Circles[0]);
                        if ((cm - co).Length > Reach) continue;
                        foreach (var shift in new[] { new Pt(co.X - cm.X, 0), new Pt(0, co.Y - cm.Y) })
                        {
                            if (shift.Length < 1e-6 || shift.Length >= AlignBy) continue;
                            if (Moved(chosen[m]!, shift, marks[m].Numbers.Count) is { } moved && Fits(moved, m))
                            {
                                chosen[m] = moved;
                                break;
                            }
                        }
                    }
        }
        Candidate? Moved(Candidate c, Pt shift, int stack)
        {
            var circles = c.Circles.Select(p => p + shift).ToArray();
            foreach (var p in circles)
                if (p.X - R < region.X0 || p.X + R > region.X1 || p.Y - R < region.Y0 || p.Y + R > region.Y1 || buffer.FreeAt(p) < R + Clear) return null;
            var u = (circles[0] - c.Target).Unit;
            var edge = circles[0] - u * R;
            if ((edge - c.Target).Length < MinLeader) return null;
            for (int s = 1; s < stack; s++)
                if (SegmentPoint(c.Target, edge, circles[s]) < R - 1e-6) return null;
            return c with { Circles = circles, Edge = edge };
        }
    }

    /// <summary>
    /// Los puntos de la pieza a los que puede ir la línea: con punto, los de dentro (a más de 1 mm del borde de lo que se ve, o lo que dé de
    /// sí) uno por celda; con flecha (lo que se ve mide menos de 2,5 mm o no cabe un punto de Ø1 dentro), los de su contorno.
    /// </summary>
    private static (List<Pt> Anchors, bool Arrow) Anchors(PickBuffer buffer, BalloonMark mark, List<int>[] pixels)
    {
        var mine = mark.Owners.Where(o => o >= 0 && o < pixels.Length).SelectMany(o => pixels[o]).ToList();
        // Tapada del todo (los imanes bajo el spinner): sin marca en esta vista; una flecha a donde está caería sobre la pieza que la tapa.
        if (mine.Count == 0) return ([], true);
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, deepest = 0;
        foreach (int i in mine)
        {
            var p = buffer.At(i);
            (x0, y0, x1, y1) = (Math.Min(x0, p.X), Math.Min(y0, p.Y), Math.Max(x1, p.X), Math.Max(y1, p.Y));
            deepest = Math.Max(deepest, buffer.InsideAt(i));
        }
        bool arrow = deepest < 0.5 || (x1 - x0 < 2.5 && y1 - y0 < 2.5);
        double depth = Math.Min(1, 0.6 * deepest);
        var eligible = arrow ? mine.Where(i => buffer.InsideAt(i) <= PickBuffer.Pixel * 1.01).ToList() : mine.Where(i => buffer.InsideAt(i) >= depth).ToList();
        // La flecha, mejor en el contorno que da al papel en blanco: en el que linda con otra pieza no se sabe a cuál de las dos señala.
        if (arrow && eligible.Where(i => Outer(buffer, i)).ToList() is { Count: > 0 } outer) eligible = outer;
        if (eligible.Count == 0) eligible = mine;
        double cell = Math.Max(1, Math.Sqrt((x1 - x0 + 1) * (y1 - y0 + 1) / 24));
        var anchors = eligible.GroupBy(i => ((int)Math.Floor((buffer.At(i).X - x0) / cell), (int)Math.Floor((buffer.At(i).Y - y0) / cell)))
            .Select(g => buffer.At(arrow ? g.First() : g.MaxBy(buffer.InsideAt))).ToList();
        // La primera, la más honda cerca del centro de lo que se ve: la que usa el orden de colocación.
        var mid = new Pt((x0 + x1) / 2, (y0 + y1) / 2);
        anchors.Sort((a, b) => (a - mid).Length.CompareTo((b - mid).Length));
        if (anchors.Count > 24) anchors = [.. anchors.Where((_, k) => k % (anchors.Count / 24 + 1) == 0)];
        return (anchors, arrow);
    }

    /// <summary>Si el píxel toca papel en blanco (o el borde del búfer).</summary>
    private static bool Outer(PickBuffer buffer, int i)
    {
        int x = i % buffer.W, y = i / buffer.W;
        return x == 0 || y == 0 || x == buffer.W - 1 || y == buffer.H - 1
            || buffer.Owner[i - 1] < 0 || buffer.Owner[i + 1] < 0 || buffer.Owner[i - buffer.W] < 0 || buffer.Owner[i + buffer.W] < 0;
    }

    private static List<Candidate> Candidates(PickBuffer buffer, BalloonMark mark, List<Pt> anchors, bool arrow, (double X0, double Y0, double X1, double Y1) region, Pt viewCenter, double reach, int angles, double free)
    {
        var owners = mark.Owners.ToHashSet();
        int stack = mark.Numbers.Count;
        var list = new List<Candidate>();
        foreach (var a in anchors)
        {
            var outward = a - viewCenter;
            outward = outward.Length > 1 ? outward.Unit : new Pt(0, 0);
            for (int k = 0; k < angles; k++)
            {
                double ang = 2 * Math.PI * k / angles;
                var u = new Pt(Math.Cos(ang), Math.Sin(ang));
                // La pila sigue en fila o en columna alejándose de la pieza.
                Pt[] ways = stack == 1 ? [new Pt(0, 0)] : [new Pt(u.X >= 0 ? 1 : -1, 0), new Pt(0, u.Y >= 0 ? 1 : -1)];
                foreach (var way in ways)
                {
                    int found = 0;
                    for (double d = R + MinLeader; d <= R + reach && found < PerRay; d += Step)
                    {
                        var c0 = a + u * d;
                        var circles = new Pt[stack];
                        bool ok = true;
                        for (int s = 0; s < stack && ok; s++)
                        {
                            circles[s] = c0 + way * (2 * R * s);
                            var c = circles[s];
                            ok = c.X - R >= region.X0 && c.X + R <= region.X1 && c.Y - R >= region.Y0 && c.Y + R <= region.Y1 && buffer.FreeAt(c) >= free;
                        }
                        var edge = c0 - u * R;
                        for (int s = 1; s < stack && ok; s++) ok = SegmentPoint(a, edge, circles[s]) >= R - 1e-6;
                        if (!ok) continue;
                        found++;
                        // Lo que la línea pasa por encima de otras piezas (y, con flecha, de la suya: la flecha llega a su contorno desde fuera).
                        double over = 0, own = 0, len = d - R;
                        for (double t = 0.5; t < len; t += 0.5)
                        {
                            int o = buffer.OwnerAt(a + u * t);
                            if (o < 0) continue;
                            if (!owners.Contains(o)) over += 0.5;
                            else if (arrow && t > 0.6) own += 0.5;
                        }
                        double turn = 4 * (1 - Pt.Dot(u, outward));
                        list.Add(new Candidate(circles, edge, a, len + 8 * over + 8 * own + turn));
                    }
                }
            }
        }
        list.Sort((p, q) => p.Cost.CompareTo(q.Cost));
        return list.Count > Kept ? list.GetRange(0, Kept) : list;
    }

    /// <summary>
    /// Dos marcas caben juntas: sus círculos no se tocan, ninguna línea cruza o roza la otra línea ni pasa por el otro círculo y sus finales
    /// quedan a <see cref="TargetGap"/> o más.
    /// </summary>
    private static bool Compatible(Candidate x, Candidate y)
    {
        foreach (var a in x.Circles)
        {
            foreach (var b in y.Circles)
                if ((a - b).Length < 2 * R + 1) return false;
            if (SegmentPoint(y.Target, y.Edge, a) < R + 0.6) return false;
        }
        foreach (var b in y.Circles)
            if (SegmentPoint(x.Target, x.Edge, b) < R + 0.6) return false;
        return (x.Target - y.Target).Length >= TargetGap && SegmentSegment(x.Target, x.Edge, y.Target, y.Edge) >= LeaderGap;
    }

    internal static double SegmentPoint(Pt a, Pt b, Pt p)
    {
        var ab = b - a;
        double l2 = Pt.Dot(ab, ab);
        double t = l2 < 1e-12 ? 0 : Math.Clamp(Pt.Dot(p - a, ab) / l2, 0, 1);
        return (a + ab * t - p).Length;
    }

    internal static double SegmentSegment(Pt a, Pt b, Pt c, Pt d)
    {
        double d1 = Pt.Cross(b - a, c - a), d2 = Pt.Cross(b - a, d - a), d3 = Pt.Cross(d - c, a - c), d4 = Pt.Cross(d - c, b - c);
        if (((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0))) return 0;
        return Math.Min(Math.Min(SegmentPoint(a, b, c), SegmentPoint(a, b, d)), Math.Min(SegmentPoint(c, d, a), SegmentPoint(c, d, b)));
    }
}
