// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.Core.Geometry;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Mechanics.Fem;

/// <summary>Qué se pinta en el mapa: von Mises (MPa) o el desplazamiento (mm).</summary>
public enum FemField { VonMises, Displacement }

/// <summary>Propiedades del material para el nivel 2: ν (si la tabla no lo trae, el típico de su clase) y E de una pieza impresa.</summary>
public static class FemMaterial
{
    /// <summary>ν de la tabla, o 0,3 en metales, madera y cartón y 0,35 en plásticos impresos.</summary>
    public static double Poisson(Material m)
    {
        ArgumentNullException.ThrowIfNull(m);
        return m.Poisson ?? (m.Kind == MaterialKind.Printed ? 0.35 : 0.3);
    }
}

/// <summary>
/// Lo que dio un estudio (diseno-mecanica.md §5.2–5.3, rondas M4.3 y M4.4): la solución, el criterio de falla del material con su FS, el
/// peor punto, las líneas para el panel y el mapa de colores sobre la malla de la pieza. No bloquea Fabricar: el bloqueo lo decide el
/// nivel 1 mientras el elemento sea el tetraedro lineal (§5.2).
/// </summary>
public sealed class FemRun
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    internal FemRun(FemStudy study, MechPart part, Material material, TriangleMesh mesh, FemSolution solution, double e, double nu, double[] tetFs, string criterion, double target, List<string> warnings)
    {
        Study = study;
        Part = part;
        Material = material;
        SourceMesh = mesh;
        Solution = solution;
        E = e;
        Nu = nu;
        Criterion = criterion;
        Target = target;
        Warnings = warnings;
        int worstTet = 0;
        for (int t = 1; t < tetFs.Length; t++)
            if (tetFs[t] < tetFs[worstTet]) worstTet = t;
        Fs = tetFs.Length > 0 ? tetFs[worstTet] : double.PositiveInfinity;
        WorstNode = solution.WorstNode();
        MaxVonMises = solution.NodeVonMises[WorstNode];
        MaxElementVonMises = Enumerable.Range(0, solution.TetStress.Length / 6).Max(t => FemSolution.VonMises(solution.TetStress.AsSpan(6 * t, 6)));
        MaxDisplacement = solution.NodeDisplacement.Max();
        Status = Fs < 1 ? CheckStatus.Fail : Fs < target || material.Confidence == Confidence.Approximate ? CheckStatus.Warning : CheckStatus.Pass;
    }

    public FemStudy Study { get; }
    public MechPart Part { get; }
    public Material Material { get; }
    /// <summary>La malla de la pieza que se voxelizó (la del visor: metros, marco de la pieza).</summary>
    public TriangleMesh SourceMesh { get; }
    public FemSolution Solution { get; }
    /// <summary>E usado (MPa): el del material, rebajado por el relleno en una pieza impresa.</summary>
    public double E { get; }
    public double Nu { get; }
    public string Criterion { get; }
    public double Target { get; }
    /// <summary>El menor FS de los tetraedros contra el criterio del material.</summary>
    public double Fs { get; }
    public CheckStatus Status { get; }
    public int WorstNode { get; }
    /// <summary>Von Mises máximo en los nodos (promedio de los tetraedros que lo tocan), MPa.</summary>
    public double MaxVonMises { get; }
    /// <summary>Von Mises máximo de un tetraedro (sin promediar), MPa.</summary>
    public double MaxElementVonMises { get; }
    public double MaxDisplacement { get; }
    public IReadOnlyList<string> Warnings { get; }

    /// <summary>El peor nodo en el marco del ensamble (mm).</summary>
    public Vec3 WorstPoint
    {
        get
        {
            var (x, y, z) = Solution.Mesh.Node(WorstNode);
            return Vec3.Transform(new Vec3((float)x, (float)y, (float)z), StrengthChecks.PoseMatrix(Part.Pose));
        }
    }

    /// <summary>Las líneas del panel: el resultado, el criterio, la malla y el cálculo.</summary>
    public List<string> Lines()
    {
        var m = Solution.Mesh;
        var w = WorstPoint;
        var lines = new List<string>
        {
            string.Create(Es, $"σ de von Mises máxima {MaxVonMises:0.##} MPa (en un tetraedro, {MaxElementVonMises:0.##}) en el peor nodo, ({w.X:0.#}; {w.Y:0.#}; {w.Z:0.#}) mm del ensamble"),
            string.Create(Es, $"Desplazamiento máximo {MaxDisplacement:0.####} mm"),
            string.Create(Es, $"FS {(double.IsPositiveInfinity(Fs) ? "∞" : Fs.ToString("0.0", Es))} (objetivo {Target:0}): {Criterion}"),
            string.Create(Es, $"Malla: {m.NodeCount} nodos, {m.TetCount} tetraedros de vóxel {m.H:0.###} mm, {m.Layers:0} capas en el espesor; volumen {m.Volume / 1000:0.##} cm³"),
            string.Create(Es, $"Gradiente conjugado: {Solution.Iterations} iteraciones, ‖r‖/‖f‖ = {Solution.Residual:0.0e+0}; ensamblado {Solution.AssembleTime.TotalSeconds:0.##} s y solución {Solution.SolveTime.TotalSeconds:0.##} s"),
            "El nivel 2 no bloquea: el tetraedro lineal es demasiado rígido en flexión; lo que bloquea es el nivel 1 (Comprobaciones).",
        };
        lines.AddRange(Warnings);
        return lines;
    }

    /// <summary>El valor del campo en cada nodo.</summary>
    public double[] Field(FemField field) => field == FemField.VonMises ? Solution.NodeVonMises : Solution.NodeDisplacement;

    /// <summary>
    /// La malla de la pieza con el mapa de colores (azul el mínimo, rojo el máximo) interpolado en sus vértices y, con
    /// <paramref name="deform"/> &gt; 0, movida por el desplazamiento por ese factor. Devuelve también el mínimo y el máximo de la escala.
    /// </summary>
    public (TriangleMesh Mesh, double Min, double Max) ColoredMesh(FemField field, double deform = 0)
    {
        var values = Field(field);
        double min = values.Min(), max = values.Max();
        var source = _refined ??= Refine(SourceMesh, Solution.Mesh.H);
        int n = source.Positions.Count;
        var positions = new Vec3[n];
        var colors = new Vector4[n];
        var normals = new Vec3[n];
        var mesh = Solution.Mesh;
        Parallel.For(0, n, i =>
        {
            var p = source.Positions[i] * 1000;
            // Un solo Locate por vértice para el color y la deformada.
            bool inside = mesh.Locate(p.X, p.Y, p.Z, out int voxel, out double s, out double t, out double u);
            colors[i] = Ramp(!inside || max <= min ? 0 : (mesh.Interpolate(values, 1, 0, voxel, s, t, u) - min) / (max - min));
            if (deform > 0 && inside)
            {
                var d = Solution.Displacements;
                p += new Vec3((float)(mesh.Interpolate(d, 3, 0, voxel, s, t, u) * deform), (float)(mesh.Interpolate(d, 3, 1, voxel, s, t, u) * deform), (float)(mesh.Interpolate(d, 3, 2, voxel, s, t, u) * deform));
            }
            positions[i] = p / 1000;
            normals[i] = source.Normals[i];
        });
        return (new TriangleMesh(positions, normals, colors, source.Indices), min, max);
    }

    private TriangleMesh? _refined;

    // Tope de triángulos del mapa: unos 30 MB de vértices en la GPU.
    private const int MaxMapTriangles = 600_000;

    /// <summary>
    /// La malla de la pieza partida hasta lados de unos 2 vóxeles: el color va por vértice y la GPU lo interpola, así que una cara larga
    /// de pocos triángulos (la de arriba de una viga) solo enseñaría el valor de sus puntas. Cada triángulo se parte en n² iguales.
    /// </summary>
    internal static TriangleMesh Refine(TriangleMesh mesh, double voxelMm)
    {
        int count = mesh.Indices.Count / 3;
        var longest = new float[count];
        for (int t = 0; t < count; t++)
        {
            Vec3 a = mesh.Positions[(int)mesh.Indices[3 * t]], b = mesh.Positions[(int)mesh.Indices[3 * t + 1]], c = mesh.Positions[(int)mesh.Indices[3 * t + 2]];
            longest[t] = MathF.Max(Vec3.Distance(a, b), MathF.Max(Vec3.Distance(b, c), Vec3.Distance(c, a)));
        }
        double edge = 2 * voxelMm / 1000;
        int Parts(int t) => Math.Clamp((int)Math.Ceiling(longest[t] / edge), 1, 64);
        long total = Enumerable.Range(0, count).Sum(t => (long)Parts(t) * Parts(t));
        if (total > MaxMapTriangles) edge *= Math.Sqrt((double)total / MaxMapTriangles);
        var positions = new List<Vec3>();
        var normals = new List<Vec3>();
        var indices = new List<uint>();
        for (int t = 0; t < count; t++)
        {
            int ia = (int)mesh.Indices[3 * t], ib = (int)mesh.Indices[3 * t + 1], ic = (int)mesh.Indices[3 * t + 2];
            Vec3 a = mesh.Positions[ia], b = mesh.Positions[ib], c = mesh.Positions[ic];
            Vec3 na = Normal(ia), nb = Normal(ib), nc = Normal(ic);
            int n = Parts(t);
            uint first = (uint)positions.Count;
            // Vértices (i, j) con i + j ≤ n, por filas de j.
            for (int j = 0; j <= n; j++)
                for (int i = 0; i + j <= n; i++)
                {
                    float u = (float)i / n, v = (float)j / n, w = 1 - u - v;
                    positions.Add(w * a + u * b + v * c);
                    var nn = w * na + u * nb + v * nc;
                    normals.Add(nn.LengthSquared() > 0 ? Vec3.Normalize(nn) : Vec3.UnitY);
                }
            uint At(int i, int j) => first + (uint)(j * (n + 1) - j * (j - 1) / 2 + i);
            for (int j = 0; j < n; j++)
                for (int i = 0; i + j < n; i++)
                {
                    indices.AddRange([At(i, j), At(i + 1, j), At(i, j + 1)]);
                    if (i + j + 1 < n) indices.AddRange([At(i + 1, j), At(i + 1, j + 1), At(i, j + 1)]);
                }
        }
        return new TriangleMesh(positions, normals, [.. Enumerable.Repeat(Vector4.One, positions.Count)], indices);

        Vec3 Normal(int i) => i < mesh.Normals.Count ? mesh.Normals[i] : Vec3.UnitY;
    }

    /// <summary>El factor de la deformada: el desplazamiento máximo se ve como el 5 % de la diagonal de la pieza (como la escala automática de SolidWorks).</summary>
    public double AutoDeformScale()
    {
        double diagonal = (SourceMesh.Max - SourceMesh.Min).Length() * 1000;
        return MaxDisplacement > 0 ? 0.05 * diagonal / MaxDisplacement : 0;
    }

    /// <summary>Escala azul, cian, verde, amarillo y rojo (la de los programas de elementos finitos), con t en [0, 1].</summary>
    public static Vector4 Ramp(double t)
    {
        t = Math.Clamp(t, 0, 1);
        ReadOnlySpan<Vec3> stops = [new(0.1f, 0.25f, 0.95f), new(0.1f, 0.85f, 0.95f), new(0.2f, 0.85f, 0.25f), new(0.95f, 0.9f, 0.15f), new(0.95f, 0.15f, 0.1f)];
        double s = t * (stops.Length - 1);
        int i = Math.Min((int)s, stops.Length - 2);
        var c = Vec3.Lerp(stops[i], stops[i + 1], (float)(s - i));
        return new Vector4(c, 1);
    }

    /// <summary>Un octaedro magenta en el peor nodo (metros, marco de la pieza), de un 3 % de la diagonal de la pieza.</summary>
    public TriangleMesh Marker()
    {
        var (x, y, z) = Solution.Mesh.Node(WorstNode);
        var c = new Vec3((float)x, (float)y, (float)z) / 1000;
        float r = Math.Max(0.0008f, 0.03f * (SourceMesh.Max - SourceMesh.Min).Length());
        Vec3[] axis = [Vec3.UnitX, -Vec3.UnitX, Vec3.UnitY, -Vec3.UnitY, Vec3.UnitZ, -Vec3.UnitZ];
        var positions = new List<Vec3>();
        var normals = new List<Vec3>();
        var indices = new List<uint>();
        foreach (int a in new[] { 0, 1 })
            foreach (int b in new[] { 2, 3 })
                foreach (int d in new[] { 4, 5 })
                {
                    Vec3 p0 = c + axis[a] * r, p1 = c + axis[b] * r, p2 = c + axis[d] * r;
                    var normal = Vec3.Normalize(Vec3.Cross(p1 - p0, p2 - p0));
                    // Hacia fuera del centro.
                    if (Vec3.Dot(normal, p0 - c) < 0) (p1, p2, normal) = (p2, p1, -normal);
                    foreach (var p in new[] { p0, p1, p2 })
                    {
                        indices.Add((uint)positions.Count);
                        positions.Add(p);
                        normals.Add(normal);
                    }
                }
        return new TriangleMesh(positions, normals, [.. Enumerable.Repeat(new Vector4(0.95f, 0.1f, 0.9f, 1), positions.Count)], indices);
    }
}

/// <summary>
/// Corre un estudio sobre su pieza: la malla del visor (la teselación de OCCT en una modelada, la de <c>MechanicsMesh</c> en las demás)
/// pasada a mm, voxelizada, con las condiciones en sus caras, el peso propio y el material, y el criterio de falla de §5.2: metales,
/// von Mises contra Sy (objetivo 2); frágiles, la tensión principal máxima contra Su (objetivo 3); impresos, σ entre capas (la normal en
/// la dirección de construcción, solo a tracción) contra el admisible entre capas y von Mises contra el del plano, con E rebajado por el
/// relleno (la masa impresa entre la maciza).
/// </summary>
public static class FemStudyRunner
{
    private const double Gravity = 9.81;

    /// <summary>
    /// <paramref name="mesh"/>: la malla del visor de la pieza (obligatoria en una modelada); <paramref name="faceTriangles"/>: los triángulos
    /// (desde 0) de esa malla que forman la cara de una referencia con Topo (lo resuelve quien tiene el kernel).
    /// </summary>
    public static FemRun Run(MechanicsModel model, FemStudy study, MaterialLibrary materials, CommercialLibrary commercials, TriangleMesh? mesh = null,
        Func<MateRef, IReadOnlyList<int>?>? faceTriangles = null, Progress.IOperationReporter? progress = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(study);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(commercials);
        var part = model.Parts.FirstOrDefault(p => p.Id == study.PartId) ?? throw new InvalidOperationException($"la pieza {study.PartId} del estudio ya no está en el montaje");
        mesh ??= part.Kind == PartKind.Modeled ? null : MechanicsMesh.Build(part, model, commercials);
        if (mesh is null || mesh.Indices.Count == 0) throw new InvalidOperationException($"{part.Name} no tiene malla{(part.Kind == PartKind.Modeled ? " (regenere la pieza)" : "")}");
        if (study.Conditions.Count == 0) throw new InvalidOperationException("el estudio no tiene apoyos ni cargas: elija caras en el 3D");
        var library = materials.With(model.Materials);
        string materialId = part.MaterialId ?? new StrengthChecks(model, materials, commercials).CommercialMaterial(part) ?? throw new InvalidOperationException($"{part.Name} no tiene material");
        var material = library.Find(materialId) ?? throw new InvalidOperationException($"el material «{materialId}» no está en la biblioteca");
        double e = material.E ?? throw new InvalidOperationException($"{material.Name} no tiene módulo E: mídalo (§5.4)");
        var warnings = new List<string>();

        progress?.Phase("fem.preparar");
        var partMesh = ToPartMesh(mesh);
        if (!partMesh.IsClosed) warnings.Add(string.Create(SpanishNumbers.Culture, $"La malla no es estanca ({partMesh.OpenEdges} aristas abiertas): el voxelizado puede dejar huecos."));
        if (material.Kind == MaterialKind.Printed)
        {
            var print = part.Print ?? PrintSettings.Default;
            var est = Fdm.Estimate(Fdm.OnBed(partMesh, print), print, material.Density, model.Printer);
            double fill = est.SolidGrams > 0 ? Math.Clamp(est.Grams / est.SolidGrams, 0.05, 1) : 1;
            e *= fill;
            // Una pared fina con sus perímetros sale maciza: no hay nada que rebajar.
            if (fill < 0.995) warnings.Add(string.Create(SpanishNumbers.Culture, $"E de {material.Name} rebajado al {fill:P0} por el relleno del {print.Infill:0} % y {print.Perimeters} perímetros: {e:0} MPa."));
        }

        cancel.ThrowIfCancellationRequested();
        progress?.Phase("fem.voxelizar");
        var tets = Voxelizer.Build(partMesh, study.MaxNodes, cancel: cancel);
        if (tets.Layers < 3) warnings.Add(string.Create(SpanishNumbers.Culture, $"Solo {tets.Layers:0} capas de elementos en el espesor más fino (el diseño pide 3): suba los nodos; la flexión sale aún más rígida."));
        double nu = FemMaterial.Poisson(material);
        var problem = new FemProblem(tets, e, nu);
        var toPart = Quaternion.Inverse(Rotation(part.Pose));
        List<MeshFace>? segmented = null;
        foreach (var c in study.Conditions)
        {
            if (c.Face.Lost) throw new InvalidOperationException($"la cara de la condición {c.Id} ({c.Face.Face}) ya no está en la pieza: vuelva a elegirla");
            var triangles = faceTriangles?.Invoke(c.Face)
                ?? (c.Face.MeshFace > 0 ? FaceOf(segmented ??= MeshFaces.Segment(mesh).Faces, c.Face.MeshFace) : null)
                ?? Geometric(mesh, c.Face);
            if (triangles.Count == 0) throw new InvalidOperationException($"no se encontró la cara de la condición {c.Id} ({c.Face.Face}) en la malla de {part.Name}");
            var face = FemFace.Of(mesh.Positions, mesh.Indices, triangles, 1000);
            var boundary = FemBoundary.Select(tets, face);
            if (boundary.Count == 0) throw new InvalidOperationException($"la cara de la condición {c.Id} ({c.Face.Face}) no toca la malla de vóxeles: suba los nodos");
            var dir = Vec3.Transform(Normalized(c.Direction), toPart);
            switch (c.Kind)
            {
                case FemConditionKind.Fixed:
                    FemBoundary.Fix(problem, boundary);
                    break;
                case FemConditionKind.Slider:
                    FemBoundary.Slide(problem, boundary, face);
                    break;
                case FemConditionKind.Force:
                    FemBoundary.Force(problem, boundary, dir.X * c.Value, dir.Y * c.Value, dir.Z * c.Value);
                    break;
                case FemConditionKind.Pressure:
                    FemBoundary.Pressure(problem, boundary, c.Value, face);
                    break;
                case FemConditionKind.Bearing:
                    if (c.Face.Kind != MateGeometry.Axis) throw new InvalidOperationException($"el perno de la condición {c.Id} va en una cara cilíndrica (un agujero)");
                    FemBoundary.Bearing(problem, boundary, (c.Face.Origin.X, c.Face.Origin.Y, c.Face.Origin.Z), (c.Face.Direction.X, c.Face.Direction.Y, c.Face.Direction.Z), (dir.X * c.Value, dir.Y * c.Value, dir.Z * c.Value));
                    break;
            }
        }

        if (study.SelfWeight)
        {
            var g = Vec3.Transform(-Vec3.UnitY, toPart) * (float)Gravity;
            problem.AddSelfWeight(material.Density, g.X, g.Y, g.Z);
        }

        if (problem.Unrestrained() is { } loose) throw new InvalidOperationException($"{part.Name} no está sujeta: {loose}; añada un empotrado o un apoyo");
        var solution = problem.Solve(progress, cancel);
        if (!solution.Converged) warnings.Add(string.Create(SpanishNumbers.Culture, $"El gradiente conjugado no llegó a la tolerancia en {solution.Iterations} iteraciones (‖r‖/‖f‖ = {solution.Residual:0.0e+0}): el resultado es aproximado."));
        var (fs, criterion, target) = Criteria(part, material, study.Duration, solution);
        return new FemRun(study, part, material, mesh, solution, e, nu, fs, criterion, target, warnings);
    }

    /// <summary>La malla del visor (metros) como malla en mm con los vértices fundidos.</summary>
    public static PartMesh ToPartMesh(TriangleMesh mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var soup = new float[mesh.Indices.Count * 3];
        for (int i = 0; i < mesh.Indices.Count; i++)
        {
            var p = mesh.Positions[(int)mesh.Indices[i]] * 1000;
            soup[3 * i] = p.X;
            soup[3 * i + 1] = p.Y;
            soup[3 * i + 2] = p.Z;
        }

        return PartMesh.FromSoup(soup);
    }

    private static List<int>? FaceOf(List<MeshFace> faces, int oneBased) => oneBased - 1 < faces.Count ? [.. faces[oneBased - 1].Triangles] : null;

    /// <summary>Sin número de cara: los triángulos que caen en el plano (o el cilindro) de la referencia, a 0,05 mm.</summary>
    private static List<int> Geometric(TriangleMesh mesh, MateRef r)
    {
        var o = new Vec3((float)r.Origin.X, (float)r.Origin.Y, (float)r.Origin.Z);
        var d = Normalized(new Geometry.Vector3((float)r.Direction.X, (float)r.Direction.Y, (float)r.Direction.Z));
        var list = new List<int>();
        for (int t = 0; t < mesh.Indices.Count / 3; t++)
        {
            Vec3 a = mesh.Positions[(int)mesh.Indices[3 * t]] * 1000, b = mesh.Positions[(int)mesh.Indices[3 * t + 1]] * 1000, c = mesh.Positions[(int)mesh.Indices[3 * t + 2]] * 1000;
            var center = (a + b + c) / 3;
            var n = Vec3.Cross(b - a, c - a);
            if (n.LengthSquared() == 0) continue;
            n = Vec3.Normalize(n);
            bool on = r.Kind switch
            {
                MateGeometry.Plane => MathF.Abs(Vec3.Dot(center - o, d)) < 0.05f && Vec3.Dot(n, d) > 0.99f,
                MateGeometry.Axis => Radial(center - o, d) is var q && MathF.Abs(q.Length() - (float)r.Radius) < Math.Max(0.05f, 0.02f * (float)r.Radius) && MathF.Abs(Vec3.Dot(n, d)) < 0.2f,
                _ => (center - o).Length() < 0.05f,
            };
            if (on) list.Add(t);
        }

        return list;

        static Vec3 Radial(Vec3 v, Vec3 axis) => v - Vec3.Dot(v, axis) * axis;
    }

    private static Vec3 Normalized(Geometry.Vector3 v)
    {
        var n = new Vec3(v.X, v.Y, v.Z);
        return n.LengthSquared() > 1e-12f ? Vec3.Normalize(n) : -Vec3.UnitY;
    }

    private static Quaternion Rotation(Pose pose)
    {
        var q = new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw);
        return q.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(q);
    }

    /// <summary>FS de cada tetraedro (admisible entre esfuerzo), el texto del criterio y el objetivo.</summary>
    private static (double[] Fs, string Criterion, double Target) Criteria(MechPart part, Material m, LoadDuration duration, FemSolution s)
    {
        int count = s.TetStress.Length / 6;
        var fs = new double[count];
        var es = SpanishNumbers.Culture;
        switch (m.Kind)
        {
            case MaterialKind.Ductile:
            {
                double sy = m.Sy ?? throw new InvalidOperationException($"{m.Name} no tiene Sy");
                for (int t = 0; t < count; t++) fs[t] = sy / Math.Max(FemSolution.VonMises(s.TetStress.AsSpan(6 * t, 6)), 1e-12);
                return (fs, string.Create(es, $"von Mises contra Sy = {sy:0} MPa de {m.Name}"), StrengthChecks.DuctileTarget);
            }
            case MaterialKind.Brittle:
            {
                double su = m.Su ?? throw new InvalidOperationException($"{m.Name} no tiene Su: mídalo (§5.4)");
                for (int t = 0; t < count; t++) fs[t] = su / Math.Max(FemSolution.Principal(s.TetStress.AsSpan(6 * t, 6)).S1, 1e-12);
                return (fs, string.Create(es, $"tensión principal máxima (Rankine) contra Su = {su:0.#} MPa de {m.Name}"), StrengthChecks.BrittleTarget);
            }
            default:
            {
                double z = Fdm.Allowable(m, duration);
                double factor = duration == LoadDuration.Sustained ? Fdm.SustainedFactor : Fdm.ShortFactor;
                double plane = (m.Su ?? m.Sy ?? throw new InvalidOperationException($"{m.Name} no tiene resistencia en el plano")) / factor;
                var build = part.Print?.BuildDirection is { } b ? Normalized(b) : Vec3.UnitZ;
                for (int t = 0; t < count; t++)
                {
                    var st = s.TetStress.AsSpan(6 * t, 6);
                    double layers = FemSolution.Normal(st, build.X, build.Y, build.Z);
                    fs[t] = Math.Min(z / Math.Max(layers, 1e-12), plane / Math.Max(FemSolution.VonMises(st), 1e-12));
                }
                string when = duration == LoadDuration.Sustained ? "sostenida" : "corta";
                return (fs, string.Create(es, $"σ entre capas contra {z:0.##} MPa y von Mises contra {plane:0.##} MPa (carga {when}, {m.Name}, construida en ({build.X:0.##}; {build.Y:0.##}; {build.Z:0.##}) de la pieza)"), 1);
            }
        }
    }
}
