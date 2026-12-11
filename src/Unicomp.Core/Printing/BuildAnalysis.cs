// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Printing;

/// <summary>Qué le pasa a cada triángulo al imprimir (el mapa de voladizos, diseno-cad.md §9).</summary>
public enum Facet : byte
{
    /// <summary>Se imprime sin más.</summary>
    Plain,
    /// <summary>A menos de 10° del voladizo máximo, o voladizo corto que no pide soporte.</summary>
    Near,
    /// <summary>Puente: horizontal y apoyado en los dos extremos, más corto que el máximo.</summary>
    Bridge,
    /// <summary>Pide soporte.</summary>
    Overhang,
    /// <summary>Apoya en la cama.</summary>
    Bed,
}

/// <summary>Un puente que sale sin soporte: largo entre apoyos (mm), altura y área.</summary>
public readonly record struct BridgeSpan(double Span, double Z, double Area);

/// <summary>Un punto donde la pieza nace en el aire (un mínimo local con material encima): dónde (marco de la malla), su altura y lo que cae hasta lo de abajo.</summary>
public readonly record struct Island(Vector3 At, double Z, double Drop);

/// <summary>
/// La pieza puesta en la cama con una dirección de construcción (diseno-cad.md §9): voladizos, soporte estimado, puentes, islas y
/// apoyo. Se rasteriza la malla girada en columnas verticales de <see cref="Cell"/> mm: en cada columna, las caras que la cortan
/// dicen dónde hay material. Una cara hacia abajo más tumbada que el voladizo máximo pide soporte, que baja en columna hasta la
/// cama o hasta la pieza; no lo pide si es un puente (horizontal, apoyado a los dos lados y más corto que <c>MaxBridge</c>) o un
/// voladizo corto (a menos de <c>ShortOverhang</c> de su apoyo, como un agujero horizontal de Ø10). Lo que no se apoya en nada
/// (una zona sin apoyo o un mínimo local de la malla: la arista de abajo de una V) es una isla y también pide soporte. No genera
/// soportes para imprimir: eso es del laminador.
/// </summary>
public sealed class BuildAnalysis
{
    private const float BedTolerance = 0.05f;

    private BuildAnalysis() { }

    /// <summary>La dirección de construcción en el marco de la malla (unitaria).</summary>
    public Vector3 Up { get; private init; }
    public double Height { get; private init; }
    /// <summary>La huella en la cama (mm, en x e y del marco de la cama).</summary>
    public double Width { get; private init; }
    public double Depth { get; private init; }
    /// <summary>Área que apoya en la cama (mm²).</summary>
    public double ContactArea { get; private init; }
    /// <summary>Área (en planta) de lo que pide soporte (mm²).</summary>
    public double OverhangArea { get; private init; }
    /// <summary>Volumen de las columnas de soporte (mm³), macizo: <see cref="SupportCost"/> lo pasa a material.</summary>
    public double SupportVolume { get; private init; }
    /// <summary>Área de la pieza que toca el soporte, arriba y abajo (mm²): las marcas que deja.</summary>
    public double SupportArea { get; private init; }
    public IReadOnlyList<BridgeSpan> Bridges { get; private init; } = [];
    public IReadOnlyList<Island> Islands { get; private init; } = [];
    /// <summary>Voladizos cortos que salen sin soporte.</summary>
    public int ShortOverhangs { get; private init; }
    /// <summary>El centro de masas cae sobre lo que apoya: no se vuelca.</summary>
    public bool Stable { get; private init; }
    /// <summary>Por triángulo de la malla.</summary>
    public IReadOnlyList<Facet> Facets { get; private init; } = [];
    /// <summary>Lado de las columnas (mm).</summary>
    public double Cell { get; private init; }

    public bool NeedsSupport => SupportVolume > 0 || Islands.Count > 0;

    /// <summary>Gramos y minutos del soporte: el laminador lo hace con relleno ralo (un 25 % del volumen de las columnas, ±50 %).</summary>
    public (double Grams, double Minutes) SupportCost(double density, PrinterSettings printer)
    {
        ArgumentNullException.ThrowIfNull(printer);
        double extruded = SupportVolume * SupportFill;
        return (extruded / 1000 * density / 1000, extruded / printer.Flow / 60);
    }

    /// <summary>Fracción del volumen de las columnas que se extruye como soporte (rejilla del 15 % más las interfaces).</summary>
    public const double SupportFill = 0.25;

    /// <summary>
    /// Analiza la malla con <paramref name="up"/> hacia arriba. <paramref name="cell"/> es el lado de las columnas; si no se da, se
    /// elige para unas 25 000 en la huella (entre 0,2 y 2 mm).
    /// </summary>
    public static BuildAnalysis Run(PartMesh mesh, Vector3 up, PrinterSettings printer, double layer = 0.2, double? cell = null)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        ArgumentNullException.ThrowIfNull(printer);
        if (cell is { } given) ArgumentOutOfRangeException.ThrowIfNegativeOrZero(given, nameof(cell));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layer);
        up = up.LengthSquared() > 1e-12f ? Vector3.Normalize(up) : Vector3.UnitZ;
        var rot = Matrix4x4.CreateFromQuaternion(Fdm.ToBed(up));
        int nv = mesh.VertexCount, nt = mesh.TriangleCount;
        var p = new Vector3[nv];
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        for (int i = 0; i < nv; i++)
        {
            p[i] = Vector3.Transform(mesh.Vertex(i), rot);
            lo = Vector3.Min(lo, p[i]);
            hi = Vector3.Max(hi, p[i]);
        }

        if (nt == 0) return new BuildAnalysis { Up = up, Facets = [], Cell = 1 };
        float zmin = lo.Z;
        var t = mesh.Triangles;
        var normal = new Vector3[nt];
        var facets = new Facet[nt];
        float sinLimit = MathF.Sin((float)(printer.OverhangAngle * Math.PI / 180)), sinNear = MathF.Sin((float)((printer.OverhangAngle - 10) * Math.PI / 180));
        for (int k = 0; k < nt; k++)
        {
            Vector3 a = p[t[3 * k]], b = p[t[3 * k + 1]], c = p[t[3 * k + 2]];
            var n = Vector3.Cross(b - a, c - a);
            normal[k] = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.Zero;
            float down = -normal[k].Z;
            facets[k] = a.Z < zmin + BedTolerance && b.Z < zmin + BedTolerance && c.Z < zmin + BedTolerance && down > 0.999f ? Facet.Bed
                : down > sinLimit + 1e-3f ? Facet.Overhang : down > sinNear ? Facet.Near : Facet.Plain;
        }

        double w = hi.X - lo.X, d = hi.Y - lo.Y;
        float h = (float)(cell ?? Math.Clamp(Math.Sqrt(Math.Max(w * d, 1) / 25000), 0.2, 2));
        var grid = new Columns(p, t, normal, lo.X, lo.Y, w, d, h);

        // Contacto con la cama: columnas cuya primera cara es una de abajo en z mínima.
        var contact = new List<Vector2>();
        for (int cIdx = 0; cIdx < grid.Count; cIdx++)
        {
            var hits = grid.Hits(cIdx);
            if (hits.Length > 0 && hits[0].Dir < 0 && hits[0].Z < zmin + BedTolerance) contact.Add(grid.Center(cIdx));
        }

        // Voladizos: cada cara hacia abajo que pide soporte, con su columna hasta lo de abajo.
        var samples = new List<Sample>();
        for (int cIdx = 0; cIdx < grid.Count; cIdx++)
        {
            var hits = grid.Hits(cIdx);
            for (int i = 0; i < hits.Length; i++)
            {
                if (hits[i].Dir > 0 || hits[i].Z < zmin + BedTolerance || facets[hits[i].Tri] != Facet.Overhang) continue;
                float below = zmin;
                bool onPart = false;
                for (int j = i - 1; j >= 0; j--)
                    if (hits[j].Dir > 0)
                    {
                        below = hits[j].Z;
                        onPart = true;
                        break;
                    }
                if (hits[i].Z - below < layer) continue; // toca lo de abajo
                samples.Add(new Sample(cIdx, hits[i].Z, below, hits[i].Tri, onPart));
            }
        }

        var comps = Components(samples, grid, h);
        double supportVolume = 0, supportArea = 0, overhangArea = 0;
        int shortOverhangs = 0;
        var bridges = new List<BridgeSpan>();
        var islands = new List<Island>();
        float cellArea = h * h;
        var rotBack = Matrix4x4.CreateFromQuaternion(Quaternion.Inverse(Fdm.ToBed(up)));
        var assigned = new Facet?[nt];
        foreach (var comp in comps)
        {
            bool horizontal = comp.All(s => -normal[s.Tri].Z > 0.985f);
            var (anchored, maxDist, twoSided) = Anchors(comp, samples, grid, h, layer, facets);
            Facet kind;
            // Un puente (horizontal y apoyado a los dos lados) se juzga solo por su largo; lo demás, por lo que sale de su apoyo.
            bool bridge = anchored && horizontal && twoSided;
            if (bridge && 2 * maxDist <= printer.MaxBridge)
            {
                kind = Facet.Bridge;
                bridges.Add(new BridgeSpan(2 * maxDist, comp.Average(s => samples[s.Index].Z) - zmin, comp.Count * cellArea));
            }
            else if (anchored && !bridge && maxDist <= printer.ShortOverhang)
            {
                kind = Facet.Near;
                shortOverhangs++;
            }
            else
            {
                kind = Facet.Overhang;
                foreach (var s in comp)
                {
                    var sample = samples[s.Index];
                    supportVolume += cellArea * (sample.Z - sample.Below);
                    supportArea += cellArea * (sample.OnPart ? 2 : 1);
                }
                overhangArea += comp.Count * cellArea;
                if (!anchored)
                {
                    var first = samples[comp[0].Index];
                    var at = grid.Center(first.Cell);
                    islands.Add(new Island(Vector3.Transform(new Vector3(at.X, at.Y, first.Z), rotBack), first.Z - zmin, first.Z - first.Below));
                }
            }

            // Un triángulo en varias zonas se queda con la peor (Near < Bridge < Overhang).
            foreach (var s in comp)
                if (assigned[s.Tri] is not { } old || kind > old) assigned[s.Tri] = kind;
        }

        // Los triángulos sin columna (los pequeños) se quedan con lo que diga su ángulo.
        for (int k = 0; k < nt; k++)
            if (assigned[k] is { } a) facets[k] = a;

        foreach (var island in VertexIslands(p, normal, t, zmin, grid, layer))
        {
            if (islands.Any(i => Vector3.Distance(Vector3.Transform(i.At, rot), island.Build) < 2 * h)) continue;
            islands.Add(new Island(Vector3.Transform(island.Build, rotBack), island.Build.Z - zmin, island.Drop));
            supportVolume += Math.Max(cellArea, 1) * island.Drop;
            supportArea += Math.Max(cellArea, 1);
        }

        var centroid = Vector3.Transform(mesh.Centroid, rot);
        // Apoyar en un punto o en una línea no sostiene la pieza: hace falta un polígono de apoyo.
        var footprint = Hull(contact);
        bool stable = footprint.Count >= 3 && Inside(footprint, new Vector2(centroid.X, centroid.Y), h);
        return new BuildAnalysis
        {
            Up = up,
            Height = hi.Z - lo.Z,
            Width = w,
            Depth = d,
            ContactArea = contact.Count * cellArea,
            OverhangArea = overhangArea,
            SupportVolume = supportVolume,
            SupportArea = supportArea,
            Bridges = bridges,
            Islands = islands,
            ShortOverhangs = shortOverhangs,
            Stable = stable,
            Facets = facets,
            Cell = h,
        };
    }

    private readonly record struct Sample(int Cell, float Z, float Below, int Tri, bool OnPart);

    private readonly record struct Member(int Index, int Tri);

    /// <summary>Zonas conexas de voladizo: columnas vecinas (4) con la cara a menos de un paso de altura.</summary>
    private static List<List<Member>> Components(List<Sample> samples, Columns grid, float h)
    {
        var parent = Enumerable.Range(0, samples.Count).ToArray();
        int Find(int x)
        {
            while (parent[x] != x) x = parent[x] = parent[parent[x]];
            return x;
        }

        var byCell = new Dictionary<int, List<int>>();
        for (int i = 0; i < samples.Count; i++)
        {
            if (!byCell.TryGetValue(samples[i].Cell, out var list)) byCell[samples[i].Cell] = list = [];
            list.Add(i);
        }

        float step = 1.05f * h + 0.05f;
        for (int i = 0; i < samples.Count; i++)
            foreach (int nc in grid.Neighbors4(samples[i].Cell))
                if (byCell.TryGetValue(nc, out var list))
                    foreach (int j in list)
                        if (MathF.Abs(samples[i].Z - samples[j].Z) <= step) parent[Find(i)] = Find(j);
        return [.. Enumerable.Range(0, samples.Count).GroupBy(Find).Select(g => g.Select(i => new Member(i, samples[i].Tri)).ToList())];
    }

    /// <summary>
    /// ¿Se apoya la zona en algo (una columna vecina con material justo debajo de su borde)? Y la distancia más larga de una columna
    /// de la zona a su apoyo (mm), y si ese punto tiene apoyos a los dos lados (un puente, no un voladizo).
    /// </summary>
    private static (bool Anchored, double MaxDist, bool TwoSided) Anchors(List<Member> comp, List<Sample> samples, Columns grid, float h, double layer, Facet[] facets)
    {
        var cells = new Dictionary<int, float>();
        foreach (var m in comp)
        {
            var s = samples[m.Index];
            if (!cells.TryGetValue(s.Cell, out float z) || s.Z < z) cells[s.Cell] = s.Z;
        }

        // La columna vecina sostiene el borde si tiene material justo debajo de él o si su cara de abajo, un poco más baja, se sostiene
        // sola (una pared inclinada menos que el voladizo, como el chaflán a 45° de un tubo: su centro cae en cualquier punto de ella).
        float reach = 1.5f * h + (float)(0.5 * layer);
        var anchors = new List<int>();
        foreach (var (c, z) in cells)
            foreach (int nc in grid.Neighbors4(c))
                if (!cells.ContainsKey(nc) && (grid.Solid(nc, z - 0.05f) || grid.SlopeUnder(nc, z, reach, facets)))
                {
                    anchors.Add(c);
                    break;
                }
        if (anchors.Count == 0) return (false, 0, false);

        // Distancia (8 vecinas, h y h√2) desde los apoyos; cada columna recuerda de qué apoyo le llega.
        var dist = new Dictionary<int, (double D, int From)>();
        var queue = new PriorityQueue<int, double>();
        foreach (int a in anchors)
        {
            dist[a] = (0.5 * h, a);
            queue.Enqueue(a, 0.5 * h);
        }

        while (queue.TryDequeue(out int c, out double dc))
        {
            if (dc > dist[c].D) continue;
            foreach (var (nc, cost) in grid.Neighbors8(c))
            {
                if (!cells.ContainsKey(nc)) continue;
                double nd = dc + cost * h;
                if (!dist.TryGetValue(nc, out var old) || nd < old.D - 1e-9)
                {
                    dist[nc] = (nd, dist[c].From);
                    queue.Enqueue(nc, nd);
                }
            }
        }

        var (far, best) = dist.MaxBy(kv => kv.Value.D);
        var at = grid.Center(far);
        var toFirst = grid.Center(best.From) - at;
        bool twoSided = anchors.Any(a => Vector2.Dot(grid.Center(a) - at, toFirst) < 0);
        return (true, best.D, twoSided);
    }

    /// <summary>
    /// Mínimos locales de la malla con material encima (la arista de abajo de una V, la punta de un cono hacia abajo): la meseta de
    /// vértices a la misma altura no tiene ningún vecino más bajo y está por encima de la cama.
    /// </summary>
    private static List<(Vector3 Build, double Drop)> VertexIslands(Vector3[] p, Vector3[] normal, uint[] t, float zmin, Columns grid, double layer)
    {
        int nv = p.Length;
        var adj = new List<int>[nv];
        var faces = new List<int>[nv];
        for (int i = 0; i < nv; i++)
        {
            adj[i] = [];
            faces[i] = [];
        }

        for (int k = 0; k < t.Length / 3; k++)
            for (int e = 0; e < 3; e++)
            {
                int a = (int)t[3 * k + e], b = (int)t[3 * k + (e + 1) % 3];
                adj[a].Add(b);
                adj[b].Add(a);
                faces[a].Add(k);
            }

        const float flat = 1e-3f;
        var seen = new bool[nv];
        var result = new List<(Vector3, double)>();
        for (int v = 0; v < nv; v++)
        {
            if (seen[v] || p[v].Z < zmin + BedTolerance) continue;
            if (adj[v].Any(n => p[n].Z < p[v].Z - flat)) continue;
            // La meseta: los vecinos a su altura; si alguno tiene un vecino más bajo, no es un mínimo.
            var plateau = new List<int> { v };
            seen[v] = true;
            bool minimum = true;
            for (int i = 0; i < plateau.Count; i++)
                foreach (int n in adj[plateau[i]])
                {
                    if (p[n].Z < p[v].Z - flat) minimum = false;
                    else if (!seen[n] && MathF.Abs(p[n].Z - p[v].Z) <= flat)
                    {
                        seen[n] = true;
                        plateau.Add(n);
                    }
                }
            if (!minimum) continue;
            float nz = 0;
            foreach (int q in plateau)
                foreach (int f in faces[q]) nz += normal[f].Z;
            if (nz >= 0) continue; // un suelo (fondo de un bolsillo): el material está debajo
            var at = p[plateau[0]];
            float below = grid.Below(at.X, at.Y, at.Z - (float)(0.5 * layer)) ?? zmin;
            if (at.Z - below < layer) continue;
            result.Add((at, at.Z - below));
        }
        return result;
    }

    /// <summary>Envolvente convexa en 2D (cadena monótona), antihoraria.</summary>
    private static List<Vector2> Hull(List<Vector2> points)
    {
        var pts = points.Distinct().OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
        if (pts.Count < 3) return pts;
        var hull = new List<Vector2>();
        static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        foreach (var pass in new[] { pts, Enumerable.Reverse(pts).ToList() })
        {
            int start = hull.Count;
            foreach (var q in pass)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], q) <= 0) hull.RemoveAt(hull.Count - 1);
                hull.Add(q);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return hull;
    }

    /// <summary>¿Cae el punto dentro del polígono convexo (con un margen de media columna)?</summary>
    private static bool Inside(List<Vector2> hull, Vector2 q, float margin)
    {
        if (hull.Count < 3) return false;
        for (int i = 0; i < hull.Count; i++)
        {
            var a = hull[i];
            var b = hull[(i + 1) % hull.Count];
            var e = b - a;
            float len = e.Length();
            if (len < 1e-9f) continue;
            if ((e.X * (q.Y - a.Y) - e.Y * (q.X - a.X)) / len < -margin) return false;
        }
        return true;
    }

    /// <summary>Una cara que corta una columna: su altura, su triángulo y si mira abajo (−1: entra en el material) o arriba (+1: sale).</summary>
    private readonly record struct Hit(float Z, int Tri, sbyte Dir);

    /// <summary>La malla rasterizada en columnas verticales: en cada una, las caras que la cortan ordenadas por altura.</summary>
    private sealed class Columns
    {
        private readonly int _nx, _ny;
        private readonly float _x0, _y0, _h;
        private readonly int[] _start;
        private readonly Hit[] _hits;

        public Columns(Vector3[] p, uint[] t, Vector3[] normal, float x0, float y0, double w, double d, float h)
        {
            _h = h;
            _nx = Math.Max(1, (int)Math.Ceiling(w / h) + 1);
            _ny = Math.Max(1, (int)Math.Ceiling(d / h) + 1);
            // Un pelo corridas: así ninguna arista pasa justo por el centro de una columna (contaría dos veces).
            _x0 = x0 - 0.5f * h + 0.0137f * h;
            _y0 = y0 - 0.5f * h + 0.0071f * h;
            var raw = new List<(int Cell, Hit Hit)>();
            for (int k = 0; k < normal.Length; k++)
            {
                if (MathF.Abs(normal[k].Z) < 1e-4f) continue;
                Vector3 a = p[t[3 * k]], b = p[t[3 * k + 1]], c = p[t[3 * k + 2]];
                int i0 = Math.Max(0, (int)MathF.Floor((MathF.Min(a.X, MathF.Min(b.X, c.X)) - _x0) / h - 0.5f));
                int i1 = Math.Min(_nx - 1, (int)MathF.Ceiling((MathF.Max(a.X, MathF.Max(b.X, c.X)) - _x0) / h - 0.5f));
                int j0 = Math.Max(0, (int)MathF.Floor((MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - _y0) / h - 0.5f));
                int j1 = Math.Min(_ny - 1, (int)MathF.Ceiling((MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - _y0) / h - 0.5f));
                float den = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
                if (MathF.Abs(den) < 1e-12f) continue;
                sbyte dir = normal[k].Z > 0 ? (sbyte)1 : (sbyte)-1;
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                    {
                        float x = _x0 + (i + 0.5f) * h, y = _y0 + (j + 0.5f) * h;
                        float l1 = ((b.Y - c.Y) * (x - c.X) + (c.X - b.X) * (y - c.Y)) / den;
                        float l2 = ((c.Y - a.Y) * (x - c.X) + (a.X - c.X) * (y - c.Y)) / den;
                        float l3 = 1 - l1 - l2;
                        if (l1 < 0 || l2 < 0 || l3 < 0) continue;
                        raw.Add((j * _nx + i, new Hit(l1 * a.Z + l2 * b.Z + l3 * c.Z, k, dir)));
                    }
            }

            raw.Sort((u, v) => u.Cell != v.Cell ? u.Cell.CompareTo(v.Cell) : u.Hit.Z.CompareTo(v.Hit.Z));
            _start = new int[_nx * _ny + 1];
            var hits = new List<Hit>(raw.Count);
            int r = 0;
            for (int cIdx = 0; cIdx < _nx * _ny; cIdx++)
            {
                _start[cIdx] = hits.Count;
                int first = hits.Count;
                for (; r < raw.Count && raw[r].Cell == cIdx; r++)
                {
                    var hit = raw[r].Hit;
                    // La misma cara partida en dos triángulos que la columna corta en su arista común: una sola.
                    if (hits.Count > first && hits[^1].Dir == hit.Dir && hit.Z - hits[^1].Z < 1e-3f) continue;
                    hits.Add(hit);
                }
            }

            _start[_nx * _ny] = hits.Count;
            _hits = [.. hits];
        }

        public int Count => _nx * _ny;

        public ReadOnlySpan<Hit> Hits(int cell) => _hits.AsSpan(_start[cell], _start[cell + 1] - _start[cell]);

        public Vector2 Center(int cell) => new(_x0 + (cell % _nx + 0.5f) * _h, _y0 + (cell / _nx + 0.5f) * _h);

        public IEnumerable<int> Neighbors4(int cell)
        {
            int i = cell % _nx, j = cell / _nx;
            if (i > 0) yield return cell - 1;
            if (i < _nx - 1) yield return cell + 1;
            if (j > 0) yield return cell - _nx;
            if (j < _ny - 1) yield return cell + _nx;
        }

        public IEnumerable<(int Cell, double Cost)> Neighbors8(int cell)
        {
            int i = cell % _nx, j = cell / _nx;
            for (int dj = -1; dj <= 1; dj++)
                for (int di = -1; di <= 1; di++)
                {
                    if ((di == 0 && dj == 0) || i + di < 0 || i + di >= _nx || j + dj < 0 || j + dj >= _ny) continue;
                    yield return (cell + dj * _nx + di, di != 0 && dj != 0 ? Math.Sqrt(2) : 1);
                }
        }

        /// <summary>¿Hay material en esa columna a la altura z? (Entre una cara de abajo y la siguiente de arriba.)</summary>
        public bool Solid(int cell, float z)
        {
            int depth = 0;
            foreach (var hit in Hits(cell))
            {
                if (hit.Z > z) break;
                depth -= hit.Dir;
            }
            return depth > 0;
        }

        /// <summary>¿Tiene la columna una cara hacia abajo que se sostiene sola entre z − reach y z?</summary>
        public bool SlopeUnder(int cell, float z, float reach, Facet[] facets)
        {
            foreach (var hit in Hits(cell))
            {
                if (hit.Z > z + 0.05f) break;
                if (hit.Dir < 0 && hit.Z >= z - reach && facets[hit.Tri] is not Facet.Overhang) return true;
            }
            return false;
        }

        /// <summary>La cara de arriba más alta por debajo de z en la columna del punto (x, y), o null si no hay.</summary>
        public float? Below(float x, float y, float z)
        {
            int i = (int)MathF.Floor((x - _x0) / _h), j = (int)MathF.Floor((y - _y0) / _h);
            if (i < 0 || i >= _nx || j < 0 || j >= _ny) return null;
            float? best = null;
            foreach (var hit in Hits(j * _nx + i))
            {
                if (hit.Z > z) break;
                if (hit.Dir > 0) best = hit.Z;
            }
            return best;
        }
    }
}
