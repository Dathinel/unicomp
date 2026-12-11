// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Geometry;

namespace Unicomp.Core.Mechanics;

public enum ContactKind
{
    /// <summary>Se meten una en otra: volumen común.</summary>
    Interference,
    /// <summary>Se tocan sin meterse (caras coincidentes: una pestaña en su ranura, un eje en su rodamiento).</summary>
    Touch,
    /// <summary>No se tocan: la holgura mínima entre las dos.</summary>
    Clearance,
}

/// <summary>Lo que hay entre dos piezas (o copias: «P8#2»): volumen común (mm³), distancia mínima (mm) y dónde; Exact si lo dio el B-rep de OCCT.</summary>
public sealed record ContactResult(string A, string B, ContactKind Kind, double Volume, double Distance, Point3d At, bool Exact)
{
    /// <summary>Lo que se meten (mm), del volumen y la superficie del común (2V/A): en un contacto, el ajuste o el error de la teselación.</summary>
    public double Depth { get; init; }

    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    public string Text(Func<string, string>? name = null)
    {
        name ??= id => id;
        string pair = $"{name(A)} y {name(B)}";
        return Kind switch
        {
            ContactKind.Interference when double.IsNaN(Volume) => $"{pair} se cortan (malla abierta: sin volumen)",
            ContactKind.Interference => string.Create(Es, $"{pair} chocan: {Volume:0.###} mm³ en común{(Exact ? " (exacto)" : "")}"),
            ContactKind.Touch when Depth > 0 => string.Create(Es, $"{pair} se tocan (ajuste de {Depth:0.###} mm)"),
            ContactKind.Touch => $"{pair} se tocan",
            _ => string.Create(Es, $"{pair}: holgura de {Distance:0.###} mm"),
        };
    }
}

/// <summary>Volumen común y distancia exactos entre dos piezas con B-rep (las modeladas, con OCCT); null si alguna no lo tiene.</summary>
public interface IExactBodies
{
    (double Volume, double Depth, double Distance, Point3d At)? Compare(MechPart a, Rigid worldA, MechPart b, Rigid worldB);
}

/// <summary>
/// Lo exacto entre dos B-rep con OCCT (§4.6): las dos formas puestas en el ensamble, su común (BRepAlgoAPI_Common: volumen y
/// superficie) y su distancia (BRepExtrema_DistShapeShape). <paramref name="shapeOf"/> da una copia de la forma de cada pieza
/// (o null si no tiene), que se libera aquí; un fallo del kernel deja la pareja a la malla.
/// </summary>
public sealed class KernelBodies(ISolidKernel kernel, Func<MechPart, Solid?> shapeOf) : IExactBodies
{
    public (double Volume, double Depth, double Distance, Point3d At)? Compare(MechPart a, Rigid worldA, MechPart b, Rigid worldB)
    {
        using var sa = shapeOf(a);
        using var sb = shapeOf(b);
        if (sa is null || sb is null) return null;
        try
        {
            using var ta = kernel.Transform(sa, worldA.ToMatrix12());
            using var tb = kernel.Transform(sb, worldB.ToMatrix12());
            var (distance, pa, pb) = kernel.Distance(ta, SubshapeKind.Solid, 0, tb, SubshapeKind.Solid, 0);
            var at = Vec.Scale(Vec.Add(pa, pb), 0.5);
            if (distance > 1e-7) return (0, 0, distance, at);
            using var common = kernel.Combine(BooleanOp.Common, ta, tb);
            var mass = kernel.MassProperties(common);
            double volume = Math.Max(0, mass.Volume);
            return (volume, mass.Area > 0 ? 2 * volume / mass.Area : 0, 0, volume > 0 ? mass.Center : at);
        }
        catch (KernelException)
        {
            return null;
        }
    }
}

public sealed class InterferenceOptions
{
    /// <summary>Dónde va cada pieza (mm); las que falten, en su Pose (el estudio de movimiento pasa aquí cada paso).</summary>
    public IReadOnlyDictionary<string, Rigid>? Frames { get; init; }
    /// <summary>Solo los pares en los que entra alguna de estas (las que se mueven); null: todos.</summary>
    public IReadOnlySet<string>? Only { get; init; }
    /// <summary>Hasta qué distancia (mm) se mide la holgura entre dos piezas que no se tocan.</summary>
    public double Margin { get; init; } = 2;
    /// <summary>Volumen común por debajo del cual dos piezas solo se tocan (mm³): caras coincidentes teseladas distinto.</summary>
    public double MinVolume { get; init; } = 0.01;
    /// <summary>
    /// Lo que pueden meterse dos piezas que solo se tocan (mm): un cilindro de 36 lados se aparta 0,04 mm del círculo en Ø21, y un
    /// ajuste a presión de láser (el mástil de Ø21,34 en el agujero de Ø21,3) es de 0,02. Lo que pasa de aquí es un choque.
    /// </summary>
    public double FitDepth { get; init; } = 0.05;
    /// <summary>La teselación (metros, en su marco) de las piezas modeladas: la da la sesión de piezas.</summary>
    public Func<MechPart, TriangleMesh?>? Modeled { get; init; }
    public IExactBodies? Exact { get; init; }
    /// <summary>Parar en la primera interferencia (el estudio de movimiento solo busca el primer choque).</summary>
    public bool FirstOnly { get; init; }
}

public sealed class InterferenceReport
{
    public List<ContactResult> Contacts { get; } = [];
    public IEnumerable<ContactResult> Interferences => Contacts.Where(c => c.Kind == ContactKind.Interference);
    /// <summary>La holgura mínima entre piezas que no se tocan (null si no hay ninguna dentro del margen).</summary>
    public ContactResult? MinClearance => Contacts.Where(c => c.Kind == ContactKind.Clearance).MinBy(c => c.Distance);
    /// <summary>Pares mirados con las cajas y pares que llegaron a la booleana.</summary>
    public int Candidates { get; internal set; }
    public int Exact { get; internal set; }
    public TimeSpan Elapsed { get; internal set; }
}

/// <summary>
/// Interferencias y holguras del ensamblaje (diseno-cad.md §4.6, ronda C4.4): primero las cajas de cada pieza; en los pares que se
/// tocan, el volumen común exacto (OCCT entre dos piezas modeladas; Manifold sobre la teselación en las demás, que es la geometría
/// que se fabrica de láminas, perfiles y comerciales) y la distancia mínima con un árbol de cajas sobre los triángulos (propio).
/// </summary>
public static class Interference
{
    /// <summary>Una pieza (o una copia) en el ensamble: su malla en mm y su árbol de cajas.</summary>
    internal sealed class Instance(string id, MechPart part, Rigid world, float[] positions, uint[] indices)
    {
        public string Id { get; } = id;
        public MechPart Part { get; } = part;
        public Rigid World { get; } = world;
        public float[] Positions { get; } = positions;
        public uint[] Indices { get; } = indices;
        public Bvh Tree { get; } = new(positions, indices);
        public (Point3d Min, Point3d Max) Box => (Tree.Min(0), Tree.Max(0));
        public MeshSolid? Solid { get; set; }
        public bool SolidTried { get; set; }
    }

    /// <summary>
    /// Lo que se puede reutilizar entre comprobaciones del mismo modelo (los pasos de un estudio de movimiento): la malla de cada pieza
    /// y, de cada pieza o copia que no se movió, su árbol de cajas y su sólido de Manifold. Se libera con <see cref="Dispose"/>.
    /// </summary>
    public sealed class Cache : IDisposable
    {
        internal Dictionary<string, TriangleMesh?> Meshes { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Instance> Placed { get; } = new(StringComparer.Ordinal);

        public void Dispose()
        {
            foreach (var inst in Placed.Values) inst.Solid?.Dispose();
            Placed.Clear();
        }
    }

    /// <summary>Para el estudio de movimiento: el primer choque de las piezas que se mueven con el resto en ese paso, o null.</summary>
    public static string? FirstClash(MechanicsModel model, CommercialLibrary commercials, IReadOnlyDictionary<string, Rigid> frames, IReadOnlySet<string> moving,
        Func<MechPart, TriangleMesh?>? modeled = null, IExactBodies? exact = null, Cache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(moving);
        if (moving.Count == 0) return null;
        var report = Check(model, commercials, new InterferenceOptions { Frames = frames, Only = moving, Margin = 0, FirstOnly = true, Modeled = modeled, Exact = exact }, cache);
        var names = model.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        return report.Interferences.FirstOrDefault()?.Text(id => names.GetValueOrDefault(id.Split('#')[0], id));
    }

    public static InterferenceReport Check(MechanicsModel model, CommercialLibrary commercials, InterferenceOptions? options = null, Cache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(commercials);
        options ??= new InterferenceOptions();
        var clock = Stopwatch.StartNew();
        var report = new InterferenceReport();
        var instances = new List<Instance>();
        var own = cache is null ? new Cache() : null;
        var store = cache ?? own!;
        TriangleMesh? MeshOf(MechPart p)
        {
            if (store.Meshes.TryGetValue(p.Id, out var known)) return known;
            try
            {
                return store.Meshes[p.Id] = p.Kind == PartKind.Modeled ? options.Modeled?.Invoke(p) : MechanicsMesh.Build(p, model, commercials);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or FormatException)
            {
                return store.Meshes[p.Id] = null;
            }
        }
        Instance Get(string id, MechPart part, Rigid world, TriangleMesh mesh)
        {
            if (store.Placed.TryGetValue(id, out var known) && known.World == world && ReferenceEquals(known.Part, part)) return known;
            if (known is not null) known.Solid?.Dispose();
            return store.Placed[id] = Place(id, part, world, mesh);
        }
        foreach (var p in model.Parts)
        {
            if (MeshOf(p) is not { } mesh || mesh.Indices.Count == 0) continue;
            var main = options.Frames is { } f && f.TryGetValue(p.Id, out var w) ? w : Rigid.FromPose(p.Pose);
            // Las copias se mueven con la pieza: el mismo desplazamiento desde su Pose.
            var delta = Rigid.FromPose(p.Pose).Inverse().Then(main);
            instances.Add(Get(p.Id, p, main, mesh));
            int k = 2;
            foreach (var copy in p.Copies ?? [])
            {
                string id = $"{p.Id}#{k++}";
                instances.Add(Get(id, p, Rigid.FromPose(copy).Then(delta), mesh));
            }
        }

        try
        {
            for (int i = 0; i < instances.Count; i++)
                for (int j = i + 1; j < instances.Count; j++)
                {
                    var (a, b) = (instances[i], instances[j]);
                    // Las copias de una misma pieza también se comparan entre sí (pinchos o tornillos repetidos que se solapan).
                    if (options.Only is { } only && !only.Contains(a.Part.Id) && !only.Contains(b.Part.Id)) continue;
                    // Dentro de un subensamblaje rígido que se mueve entero nada cambia de un paso a otro.
                    if (options.Only is { } moved && moved.Contains(a.Part.Id) && moved.Contains(b.Part.Id) && AssemblySolver.BodyOf(model, a.Part) == AssemblySolver.BodyOf(model, b.Part)) continue;
                    if (BoxGap(a.Box, b.Box) > Math.Max(options.Margin, 1e-3)) continue;
                    report.Candidates++;
                    if (Compare(a, b, options, report) is { } c && (c.Kind != ContactKind.Clearance || c.Distance <= options.Margin))
                    {
                        report.Contacts.Add(c);
                        if (options.FirstOnly && c.Kind == ContactKind.Interference) return report;
                    }
                }
        }
        finally
        {
            own?.Dispose();
            report.Elapsed = clock.Elapsed;
        }
        return report;
    }

    private static Instance Place(string id, MechPart part, Rigid world, TriangleMesh mesh)
    {
        var positions = new float[mesh.Positions.Count * 3];
        for (int v = 0; v < mesh.Positions.Count; v++)
        {
            var p = mesh.Positions[v];
            var q = world.Apply(new Point3d(p.X * 1000.0, p.Y * 1000.0, p.Z * 1000.0));
            positions[v * 3] = (float)q.X;
            positions[v * 3 + 1] = (float)q.Y;
            positions[v * 3 + 2] = (float)q.Z;
        }
        return new Instance(id, part, world, positions, [.. mesh.Indices]);
    }

    private static double BoxGap((Point3d Min, Point3d Max) a, (Point3d Min, Point3d Max) b)
    {
        double dx = Math.Max(0, Math.Max(a.Min.X - b.Max.X, b.Min.X - a.Max.X));
        double dy = Math.Max(0, Math.Max(a.Min.Y - b.Max.Y, b.Min.Y - a.Max.Y));
        double dz = Math.Max(0, Math.Max(a.Min.Z - b.Max.Z, b.Min.Z - a.Max.Z));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private static ContactResult? Compare(Instance a, Instance b, InterferenceOptions options, InterferenceReport report)
    {
        if (a.Part.Kind == PartKind.Modeled && b.Part.Kind == PartKind.Modeled && options.Exact?.Compare(a.Part, a.World, b.Part, b.World) is { } exact)
        {
            report.Exact++;
            var exactKind = exact.Volume > options.MinVolume && exact.Depth > options.FitDepth ? ContactKind.Interference : exact.Distance < 1e-6 ? ContactKind.Touch : ContactKind.Clearance;
            return new ContactResult(a.Id, b.Id, exactKind, exact.Volume, exact.Distance, exact.At, true) { Depth = exact.Depth };
        }

        var (distance, at) = Bvh.Distance(a.Tree, b.Tree, Math.Max(options.Margin, 1e-3));
        if (distance > 1e-4) return double.IsPositiveInfinity(distance) ? null : new ContactResult(a.Id, b.Id, ContactKind.Clearance, 0, distance, at, false);
        // Se tocan o se cortan: el volumen común sobre la teselación decide (la booleana de Manifold sale más barata que buscar cruces).
        var (volume, area) = CommonVolume(a, b);
        report.Exact++;
        if (double.IsNaN(volume))
            return new ContactResult(a.Id, b.Id, Bvh.Cross(a.Tree, b.Tree) ? ContactKind.Interference : ContactKind.Touch, double.NaN, 0, at, false);
        double depth = area > 0 ? 2 * volume / area : 0;
        var kind = volume > options.MinVolume && depth > options.FitDepth ? ContactKind.Interference : ContactKind.Touch;
        return new ContactResult(a.Id, b.Id, kind, volume, 0, at, false) { Depth = volume > options.MinVolume ? depth : 0 };
    }

    /// <summary>Volumen y superficie del común con Manifold; NaN si alguna malla no es estanca o Manifold no está.</summary>
    private static (double Volume, double Area) CommonVolume(Instance a, Instance b)
    {
        var sa = SolidOf(a);
        var sb = SolidOf(b);
        if (sa is null || sb is null) return (double.NaN, 0);
        using var common = sa.Intersection(sb);
        return common.Status == MeshStatus.Ok ? (common.Volume, common.SurfaceArea) : (double.NaN, 0);
    }

    private static MeshSolid? SolidOf(Instance inst)
    {
        if (inst.SolidTried) return inst.Solid;
        inst.SolidTried = true;
        if (MeshSolid.Availability() is not null) return null;
        try
        {
            var solid = MeshSolid.FromTriangles(inst.Positions, inst.Indices);
            if (solid.Status != MeshStatus.Ok || solid.IsEmpty)
            {
                solid.Dispose();
                return null;
            }
            return inst.Solid = solid;
        }
        catch (KernelException)
        {
            return null;
        }
    }

    /// <summary>
    /// Árbol de cajas sobre los triángulos (mm): nodos con su caja, hojas de hasta 4 triángulos. Da la distancia mínima entre dos
    /// mallas (con poda por la distancia entre cajas) y si alguna arista de una corta un triángulo de la otra.
    /// </summary>
    internal sealed class Bvh
    {
        private readonly float[] _p;
        private readonly uint[] _i;
        private readonly int[] _tris;
        private readonly List<(Point3d Min, Point3d Max, int Left, int Right, int Start, int Count)> _nodes = [];

        public Bvh(float[] positions, uint[] indices)
        {
            _p = positions;
            _i = indices;
            _tris = [.. Enumerable.Range(0, indices.Length / 3)];
            if (_tris.Length > 0) Build(0, _tris.Length);
            else _nodes.Add((default, default, -1, -1, 0, 0));
        }

        public Point3d Min(int node) => _nodes[node].Min;
        public Point3d Max(int node) => _nodes[node].Max;

        private Point3d V(int vertex) => new(_p[vertex * 3], _p[vertex * 3 + 1], _p[vertex * 3 + 2]);

        public (Point3d A, Point3d B, Point3d C) Triangle(int t) => (V((int)_i[t * 3]), V((int)_i[t * 3 + 1]), V((int)_i[t * 3 + 2]));

        private int Build(int start, int count)
        {
            double[] min = [double.MaxValue, double.MaxValue, double.MaxValue], max = [double.MinValue, double.MinValue, double.MinValue];
            for (int k = start; k < start + count; k++)
            {
                var (a, b, c) = Triangle(_tris[k]);
                foreach (var p in new[] { a, b, c })
                {
                    min[0] = Math.Min(min[0], p.X); min[1] = Math.Min(min[1], p.Y); min[2] = Math.Min(min[2], p.Z);
                    max[0] = Math.Max(max[0], p.X); max[1] = Math.Max(max[1], p.Y); max[2] = Math.Max(max[2], p.Z);
                }
            }
            int node = _nodes.Count;
            _nodes.Add((new Point3d(min[0], min[1], min[2]), new Point3d(max[0], max[1], max[2]), -1, -1, start, count));
            if (count <= 4) return node;
            int axis = max[0] - min[0] >= max[1] - min[1] && max[0] - min[0] >= max[2] - min[2] ? 0 : max[1] - min[1] >= max[2] - min[2] ? 1 : 2;
            double Center(int t)
            {
                var (a, b, c) = Triangle(t);
                return axis == 0 ? a.X + b.X + c.X : axis == 1 ? a.Y + b.Y + c.Y : a.Z + b.Z + c.Z;
            }
            Array.Sort(_tris, start, count, Comparer<int>.Create((x, y) => Center(x).CompareTo(Center(y))));
            int half = count / 2;
            int left = Build(start, half);
            int right = Build(start + half, count - half);
            _nodes[node] = _nodes[node] with { Left = left, Right = right };
            return node;
        }

        private static double Gap((Point3d Min, Point3d Max, int, int, int, int) a, (Point3d Min, Point3d Max, int, int, int, int) b) => BoxGap((a.Min, a.Max), (b.Min, b.Max));

        /// <summary>Distancia mínima entre las dos mallas si es menor que <paramref name="limit"/> (si no, infinito), y el punto medio entre los dos más cercanos.</summary>
        public static (double Distance, Point3d At) Distance(Bvh a, Bvh b, double limit)
        {
            double best = limit;
            Point3d at = default;
            bool found = false;
            var stack = new Stack<(int, int)>();
            stack.Push((0, 0));
            // Por debajo de 1e-4 mm ya se tocan: lo demás lo decide la booleana.
            while (stack.Count > 0 && best > 1e-4)
            {
                var (na, nb) = stack.Pop();
                var (x, y) = (a._nodes[na], b._nodes[nb]);
                if (Gap(x, y) > best) continue;
                if (x.Left < 0 && y.Left < 0)
                {
                    for (int i = x.Start; i < x.Start + x.Count; i++)
                        for (int j = y.Start; j < y.Start + y.Count; j++)
                        {
                            var (d, p, q) = TriangleDistance(a.Triangle(a._tris[i]), b.Triangle(b._tris[j]));
                            if (d <= best)
                            {
                                best = d;
                                at = Vec.Scale(Vec.Add(p, q), 0.5);
                                found = true;
                            }
                        }
                }
                else if (y.Left < 0 || (x.Left >= 0 && x.Count >= y.Count))
                {
                    stack.Push((x.Left, nb));
                    stack.Push((x.Right, nb));
                }
                else
                {
                    stack.Push((na, y.Left));
                    stack.Push((na, y.Right));
                }
            }
            return (found ? best : double.PositiveInfinity, at);
        }

        /// <summary>
        /// El primer triángulo que corta el rayo (origen o, dirección unitaria d) antes de <paramref name="maxT"/> y que acepta
        /// <paramref name="accept"/> (por índice de triángulo): su distancia y su índice, o (∞, −1). Möller–Trumbore en cada hoja.
        /// </summary>
        public (double T, int Triangle) Ray(Point3d o, Point3d d, double maxT, Func<int, bool> accept)
        {
            double best = maxT;
            int hit = -1;
            var stack = new Stack<int>();
            stack.Push(0);
            while (stack.Count > 0)
            {
                var n = _nodes[stack.Pop()];
                if (n.Count == 0 || !RayBox(o, d, n.Min, n.Max, best)) continue;
                if (n.Left >= 0)
                {
                    stack.Push(n.Left);
                    stack.Push(n.Right);
                    continue;
                }
                for (int k = n.Start; k < n.Start + n.Count; k++)
                {
                    var (a, b, c) = Triangle(_tris[k]);
                    var e1 = Vec.Sub(b, a);
                    var e2 = Vec.Sub(c, a);
                    var p = Vec.Cross(d, e2);
                    double det = Vec.Dot(e1, p);
                    if (Math.Abs(det) < 1e-14) continue;
                    var s = Vec.Sub(o, a);
                    double u = Vec.Dot(s, p) / det;
                    if (u < 0 || u > 1) continue;
                    var q = Vec.Cross(s, e1);
                    double v = Vec.Dot(d, q) / det;
                    if (v < 0 || u + v > 1) continue;
                    double t = Vec.Dot(e2, q) / det;
                    if (t <= 1e-6 || t >= best || !accept(_tris[k])) continue;
                    best = t;
                    hit = _tris[k];
                }
            }
            return (hit >= 0 ? best : double.PositiveInfinity, hit);
        }

        private static bool RayBox(Point3d o, Point3d d, Point3d min, Point3d max, double limit)
        {
            double t0 = 0, t1 = limit;
            for (int axis = 0; axis < 3; axis++)
            {
                double oo = axis == 0 ? o.X : axis == 1 ? o.Y : o.Z, dd = axis == 0 ? d.X : axis == 1 ? d.Y : d.Z;
                double lo = axis == 0 ? min.X : axis == 1 ? min.Y : min.Z, hi = axis == 0 ? max.X : axis == 1 ? max.Y : max.Z;
                if (Math.Abs(dd) < 1e-15)
                {
                    if (oo < lo - 1e-9 || oo > hi + 1e-9) return false;
                    continue;
                }
                double a = (lo - oo) / dd, b = (hi - oo) / dd;
                if (a > b) (a, b) = (b, a);
                t0 = Math.Max(t0, a - 1e-9);
                t1 = Math.Min(t1, b + 1e-9);
                if (t0 > t1) return false;
            }
            return true;
        }

        /// <summary>¿Alguna arista de una malla atraviesa un triángulo de la otra? (Para mallas abiertas, sin volumen.)</summary>
        public static bool Cross(Bvh a, Bvh b)
        {
            var stack = new Stack<(int, int)>();
            stack.Push((0, 0));
            while (stack.Count > 0)
            {
                var (na, nb) = stack.Pop();
                var (x, y) = (a._nodes[na], b._nodes[nb]);
                if (Gap(x, y) > 0) continue;
                if (x.Left < 0 && y.Left < 0)
                {
                    for (int i = x.Start; i < x.Start + x.Count; i++)
                        for (int j = y.Start; j < y.Start + y.Count; j++)
                            if (Pierces(a.Triangle(a._tris[i]), b.Triangle(b._tris[j]), strict: true) || Pierces(b.Triangle(b._tris[j]), a.Triangle(a._tris[i]), strict: true)) return true;
                }
                else if (y.Left < 0 || (x.Left >= 0 && x.Count >= y.Count))
                {
                    stack.Push((x.Left, nb));
                    stack.Push((x.Right, nb));
                }
                else
                {
                    stack.Push((na, y.Left));
                    stack.Push((na, y.Right));
                }
            }
            return false;
        }
    }

    /// <summary>Distancia entre dos triángulos y los puntos más cercanos: 0 si se cortan; si no, lo menor de 6 punto–triángulo y 9 arista–arista.</summary>
    internal static (double Distance, Point3d P, Point3d Q) TriangleDistance((Point3d A, Point3d B, Point3d C) s, (Point3d A, Point3d B, Point3d C) t)
    {
        if (Pierces(s, t, strict: false) || Pierces(t, s, strict: false))
        {
            var mid = Vec.Scale(Vec.Add(Vec.Add(s.A, s.B), s.C), 1.0 / 3);
            return (0, mid, mid);
        }
        double best = double.MaxValue;
        Point3d bp = default, bq = default;
        for (int i = 0; i < 3; i++)
        {
            Point3d p = Corner(s, i), q = ClosestOnTriangle(p, t.A, t.B, t.C);
            double d = Vec.Distance(p, q);
            if (d < best) (best, bp, bq) = (d, p, q);
            q = Corner(t, i);
            p = ClosestOnTriangle(q, s.A, s.B, s.C);
            d = Vec.Distance(p, q);
            if (d < best) (best, bp, bq) = (d, p, q);
            for (int j = 0; j < 3; j++)
            {
                (p, q) = ClosestSegments(Corner(s, i), Corner(s, (i + 1) % 3), Corner(t, j), Corner(t, (j + 1) % 3));
                d = Vec.Distance(p, q);
                if (d < best) (best, bp, bq) = (d, p, q);
            }
        }
        return (best, bp, bq);
    }

    /// <summary>¿Alguna arista de <paramref name="s"/> atraviesa el triángulo <paramref name="t"/>? Con strict, tocar el borde o ser coplanaria no cuenta.</summary>
    private static bool Pierces((Point3d A, Point3d B, Point3d C) s, (Point3d A, Point3d B, Point3d C) t, bool strict)
    {
        var n = Vec.Cross(Vec.Sub(t.B, t.A), Vec.Sub(t.C, t.A));
        double nn = Vec.Length(n);
        if (nn < 1e-18) return false;
        n = Vec.Scale(n, 1 / nn);
        double eps = strict ? 1e-4 : 0;
        for (int i = 0; i < 3; i++)
        {
            Point3d p = Corner(s, i), q = Corner(s, (i + 1) % 3);
            double dp = Vec.Dot(Vec.Sub(p, t.A), n), dq = Vec.Dot(Vec.Sub(q, t.A), n);
            if (strict ? dp * dq >= -eps * eps || Math.Abs(dp) < eps || Math.Abs(dq) < eps : dp * dq > 0 || dp == dq) continue;
            var x = Vec.Add(p, Vec.Scale(Vec.Sub(q, p), dp / (dp - dq)));
            if (Inside(x, t, n, strict ? 1e-9 : -1e-12)) return true;
        }
        return false;
    }

    private static Point3d Corner((Point3d A, Point3d B, Point3d C) t, int i) => i == 0 ? t.A : i == 1 ? t.B : t.C;

    private static bool Inside(Point3d x, (Point3d A, Point3d B, Point3d C) t, Point3d n, double margin) =>
        Vec.Dot(Vec.Cross(Vec.Sub(t.B, t.A), Vec.Sub(x, t.A)), n) > margin
        && Vec.Dot(Vec.Cross(Vec.Sub(t.C, t.B), Vec.Sub(x, t.B)), n) > margin
        && Vec.Dot(Vec.Cross(Vec.Sub(t.A, t.C), Vec.Sub(x, t.C)), n) > margin;

    /// <summary>El punto del triángulo más cercano a p (Ericson, «Real-Time Collision Detection» §5.1.5).</summary>
    internal static Point3d ClosestOnTriangle(Point3d p, Point3d a, Point3d b, Point3d c)
    {
        var ab = Vec.Sub(b, a);
        var ac = Vec.Sub(c, a);
        var ap = Vec.Sub(p, a);
        double d1 = Vec.Dot(ab, ap), d2 = Vec.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        var bp = Vec.Sub(p, b);
        double d3 = Vec.Dot(ab, bp), d4 = Vec.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        double vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return Vec.Add(a, Vec.Scale(ab, d1 / (d1 - d3)));
        var cp = Vec.Sub(p, c);
        double d5 = Vec.Dot(ab, cp), d6 = Vec.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        double vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return Vec.Add(a, Vec.Scale(ac, d2 / (d2 - d6)));
        double va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return Vec.Add(b, Vec.Scale(Vec.Sub(c, b), (d4 - d3) / (d4 - d3 + (d5 - d6))));
        double denom = 1 / (va + vb + vc);
        return Vec.Add(a, Vec.Add(Vec.Scale(ab, vb * denom), Vec.Scale(ac, vc * denom)));
    }

    /// <summary>Los puntos más cercanos entre los segmentos p1–q1 y p2–q2 (Ericson §5.1.9).</summary>
    internal static (Point3d P, Point3d Q) ClosestSegments(Point3d p1, Point3d q1, Point3d p2, Point3d q2)
    {
        var d1 = Vec.Sub(q1, p1);
        var d2 = Vec.Sub(q2, p2);
        var r = Vec.Sub(p1, p2);
        double a = Vec.Dot(d1, d1), e = Vec.Dot(d2, d2), f = Vec.Dot(d2, r);
        double s, t;
        if (a <= 1e-18 && e <= 1e-18) return (p1, p2);
        if (a <= 1e-18)
        {
            s = 0;
            t = Math.Clamp(f / e, 0, 1);
        }
        else
        {
            double c = Vec.Dot(d1, r);
            if (e <= 1e-18)
            {
                t = 0;
                s = Math.Clamp(-c / a, 0, 1);
            }
            else
            {
                double b = Vec.Dot(d1, d2), denom = a * e - b * b;
                s = denom > 1e-18 ? Math.Clamp((b * f - c * e) / denom, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        return (Vec.Add(p1, Vec.Scale(d1, s)), Vec.Add(p2, Vec.Scale(d2, t)));
    }
}
