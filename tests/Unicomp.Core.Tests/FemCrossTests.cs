// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Mechanics.Fem;
using Unicomp.Core.Serialization;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>
/// Prueba cruzada del nivel 1 y el nivel 2 en las cinco filas de las monedas (diseno-mecanica.md §5.2, ronda M4.5), con las piezas, las
/// cargas y los apoyos del ensamble de <c>guias\monedas-mecanica.unicomp</c>. El nivel 1 cuenta la sección llena (solid = 1) y el nivel
/// 2 el material macizo, para comparar lo mismo; las diferencias y por qué van en experimentos.md §18. Las tolerancias son las de esa
/// tabla: el tetraedro lineal es rígido en flexión y los apoyos y las cargas puntuales del nivel 2 son caras y nodos, no puntos.
/// </summary>
public class FemCrossTests(ITestOutputHelper output)
{
    private static readonly Lazy<MechanicsModel> Coins = new(() =>
    {
        string path = Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "guias", CoinsMechanics.File);
        using var s = File.OpenRead(path);
        return UnicompFile.Load(s).Mechanics;
    });

    /// <summary>Una pieza del ensamble voxelizada, con lo que hace falta para poner apoyos y cargas en coordenadas del ensamble.</summary>
    private sealed class Piece
    {
        public Piece(MechanicsModel model, string name, int nodes)
        {
            Part = model.Parts.Single(p => p.Name == name);
            var mesh = model.MeshOf(Part)!;
            Mesh = Voxelizer.Build(mesh, nodes);
            Pose = StrengthChecks.PoseMatrix(Part.Pose);
            Matrix4x4.Invert(Pose, out Inverse);
            var material = MechanicsLibraryTests.Materials().Find(Part.MaterialId!)!;
            Problem = new FemProblem(Mesh, material.E!.Value, FemMaterial.Poisson(material));
            Skin = FemBoundary.Nodes(Mesh, Enumerable.Range(0, Mesh.Boundary.Length / 3));
            Density = material.Density;
        }

        public MechPart Part { get; }
        public TetMesh Mesh { get; }
        public Matrix4x4 Pose { get; }
        public readonly Matrix4x4 Inverse;
        public FemProblem Problem { get; }
        public HashSet<int> Skin { get; }
        public double Density { get; }

        public Vector3 At(int node)
        {
            var (x, y, z) = Mesh.Node(node);
            return Vector3.Transform(new Vector3((float)x, (float)y, (float)z), Pose);
        }

        public Vector3 ToPart(Vector3 direction) => Vector3.TransformNormal(direction, Inverse);

        public List<int> Nodes(Func<Vector3, bool> where, bool skin = true) => [.. Enumerable.Range(0, Mesh.NodeCount).Where(n => (!skin || Skin.Contains(n)) && where(At(n)))];

        /// <summary>Una fuerza (N, ensamble) repartida en los <paramref name="count"/> nodos de la piel más cercanos al punto.</summary>
        public void Load(Vector3 point, Vector3 force, int count = 12)
        {
            var nodes = Skin.OrderBy(n => (At(n) - point).LengthSquared()).Take(count).ToList();
            var f = ToPart(force) / nodes.Count;
            foreach (int n in nodes) Problem.AddForce(n, f.X, f.Y, f.Z);
        }

        public void Fix(IEnumerable<int> nodes, Vector3 direction)
        {
            var d = ToPart(direction);
            foreach (int n in nodes) Problem.FixDirection(n, d.X, d.Y, d.Z);
        }

        public void Weight()
        {
            var g = ToPart(-Vector3.UnitY) * 9.81f;
            Problem.AddSelfWeight(Density, g.X, g.Y, g.Z);
        }

        /// <summary>La componente normal de la tensión de un nodo en una dirección del ensamble.</summary>
        public double Normal(FemSolution s, int node, Vector3 direction)
        {
            var d = Vector3.Normalize(ToPart(direction));
            return FemSolution.Normal(s.NodeStress.AsSpan(6 * node, 6), d.X, d.Y, d.Z);
        }

        public Vector3 Displacement(FemSolution s, int node) => Vector3.TransformNormal(new Vector3((float)s.Displacements[3 * node], (float)s.Displacements[3 * node + 1], (float)s.Displacements[3 * node + 2]), Pose);
    }

    /// <summary>El nivel 1 con la sección llena en las filas que cortan malla.</summary>
    private static Dictionary<string, CheckResult> Level1Solid()
    {
        var m = MechanicsAlternatives.Clone(Coins.Value);
        for (int i = 0; i < m.Checks.Count; i++)
            if (m.Checks[i].Id is "E1" or "E2" or "E5")
                m.Checks[i] = m.Checks[i] with { Params = new Dictionary<string, Expr>(m.Checks[i].Params) { ["solid"] = 1 } };
        return new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run().ToDictionary(c => c.Id);
    }

    private void Row(string id, string what, double level1, double level2, string unit)
    {
        output.WriteLine(string.Create(SpanishNumbers.Culture, $"{id} {what}: nivel 1 {level1:0.###} {unit}, nivel 2 {level2:0.###} {unit} ({level2 / level1 - 1:+0.0 %;-0.0 %})"));
    }

    /// <summary>
    /// E1, viga continua del pórtico de x −50 a 315 sobre P1, el puntal (226) y P2. En la maqueta la viga son dos tubos (t_P1-P2_1 y _2) que
    /// el nivel 1 toma como una sola viga con la sección de t_P1-P2_2; el nivel 2 calcula esa misma viga: un tubo cuadrado de 16 mm con la
    /// pared que da el área del corte, voxelizado como una pieza, con las siete cargas encima y los tres apoyos debajo. Se cruzan la
    /// reacción del puntal y la flecha del tramo P1-puntal.
    /// </summary>
    [Fact]
    public void Beam_of_the_portal_E1()
    {
        var model = Coins.Value;
        var l1 = Level1Solid()["E1"];
        var tube = model.Parts.Single(p => p.Name == "t_P1-P2_2");
        var cut = MeshSection.Cut(model.MeshOf(tube)!, 0, 200, StrengthChecks.PoseMatrix(tube.Pose));
        const double side = 16, x0 = -50, x1 = 315;
        double wall = (side - Math.Sqrt(side * side - cut.A)) / 2;
        var tets = Voxelizer.Build(SquareTube(x0, x1, side, wall), 60_000);
        var material = MechanicsLibraryTests.Materials().Find(tube.MaterialId!)!;
        var p = new FemProblem(tets, material.E!.Value, FemMaterial.Poisson(material));
        var skin = FemBoundary.Nodes(tets, Enumerable.Range(0, tets.Boundary.Length / 3));
        double h = tets.H;
        double[] supports = [x0, 226, x1];
        var rows = supports.Select(s => skin.Where(n => tets.Node(n) is var q && Math.Abs(q.X - Math.Clamp(s, x0 + h / 2, x1 - h / 2)) <= 1.01 * h && q.Y < 1e-6).ToList()).ToList();
        Assert.All(rows, r => Assert.NotEmpty(r));
        foreach (var r in rows)
            foreach (int n in r) p.FixDirection(n, 0, 1, 0);
        foreach (int n in rows[0]) p.FixDirection(n, 1, 0, 0);
        foreach (int n in rows[0].Concat(rows[2])) p.FixDirection(n, 0, 0, 1);
        foreach (var load in model.Loads.Where(l => l.PartId == tube.Id && l.Kind == LoadKind.Mass))
        {
            var top = skin.Where(n => tets.Node(n) is var q && q.Y > side - 1e-6).OrderBy(n => Math.Abs(tets.Node(n).X - load.Point.X)).Take(8).ToList();
            foreach (int n in top) p.AddForce(n, 0, -load.Value * Formulas.Gravity / top.Count, 0);
        }
        p.AddSelfWeight(material.Density, 0, -Formulas.Gravity, 0);
        var s = p.Solve();
        // Viga de 365 mm con paredes de 2 vóxeles: el CG con Jacobi puede no llegar a 1e-8 en 5000 iteraciones; para cruzar basta 1e-5.
        output.WriteLine(string.Create(SpanishNumbers.Culture, $"E1: {s.Iterations} iteraciones, ‖r‖/‖f‖ = {s.Residual:0.0e+0}, {s.SolveTime.TotalSeconds:0.#} s"));
        Assert.True(s.Residual < 1e-5);
        // Reacción del puntal: (K·u − f) en y de sus nodos.
        var k = p.Assemble();
        var ku = new double[k.Size];
        k.Multiply(s.Displacements, ku);
        double strut = rows[1].Sum(n => ku[3 * n + 1] - p.Forces[3 * n + 1]);
        var numbers = System.Text.RegularExpressions.Regex.Match(l1.Why, @"reacciones ([^N]+) N").Groups[1].Value.Split(", ").Select(x => double.Parse(x, SpanishNumbers.Culture)).ToList();
        Row("E1", $"reacción del puntal ({tets.NodeCount} nodos, vóxel {h:0.##} mm, pared {wall:0.##} mm, {tets.Layers:0} capas)", numbers[1], strut, "N");
        double sag = skin.Where(n => tets.Node(n) is var q && q.X > x0 && q.X < 226 && Math.Abs(q.Y - side / 2) < h && Math.Abs(q.Z) < side / 2 + 1e-6).Max(n => -s.Displacements[3 * n + 1]);
        double book = double.Parse(System.Text.RegularExpressions.Regex.Match(l1.Why, @"tramo 1 \(\d+ mm\): σ [\d,]+ MPa, flecha ([\d,]+) mm").Groups[1].Value, SpanishNumbers.Culture);
        Row("E1", "flecha del tramo P1-puntal", book, sag, "mm");
        Assert.InRange(strut / numbers[1], 0.9, 1.1);
        Assert.InRange(sag / book, 0.9, 1.05);
    }

    /// <summary>Tubo cuadrado a lo largo de x (de x0 a x1), de lado <paramref name="side"/> y pared <paramref name="wall"/>, con y de 0 a side y z centrada.</summary>
    internal static PartMesh SquareTube(double x0, double x1, double side, double wall)
    {
        var soup = new List<float>();
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 outward)
        {
            if (Vector3.Dot(Vector3.Cross(b - a, c - a), outward) < 0) (b, d) = (d, b);
            foreach (var v in new[] { a, b, c, a, c, d }) soup.AddRange([v.X, v.Y, v.Z]);
        }
        float h = (float)(side / 2), w = (float)wall, s = (float)side;
        foreach (var (lo, hi, sign) in new[] { (0f, s, 1f), (w, s - w, -1f) })
        {
            float zl = -h + (lo == 0 ? 0 : w), zh = h - (lo == 0 ? 0 : w);
            Vector3 P(float x, float y, float z) => new(x, y, z);
            float a = (float)x0, b = (float)x1;
            Quad(P(a, lo, zl), P(b, lo, zl), P(b, lo, zh), P(a, lo, zh), -Vector3.UnitY * sign);
            Quad(P(a, hi, zl), P(b, hi, zl), P(b, hi, zh), P(a, hi, zh), Vector3.UnitY * sign);
            Quad(P(a, lo, zl), P(b, lo, zl), P(b, hi, zl), P(a, hi, zl), -Vector3.UnitZ * sign);
            Quad(P(a, lo, zh), P(b, lo, zh), P(b, hi, zh), P(a, hi, zh), Vector3.UnitZ * sign);
        }
        // Las dos puntas: el anillo entre el cuadrado de fuera y el de dentro, en cuatro trapecios.
        foreach (var (x, outward) in new[] { ((float)x0, -Vector3.UnitX), ((float)x1, Vector3.UnitX) })
        {
            Vector3[] o = [new(x, 0, -h), new(x, s, -h), new(x, s, h), new(x, 0, h)];
            Vector3[] i = [new(x, w, -h + w), new(x, s - w, -h + w), new(x, s - w, h - w), new(x, w, h - w)];
            for (int k = 0; k < 4; k++) Quad(o[k], o[(k + 1) % 4], i[(k + 1) % 4], i[k], outward);
        }
        return PartMesh.FromSoup(soup.ToArray());
    }
    /// <summary>E2, columna F4-P1: el nivel 2 lineal no calcula el pandeo; se cruza la compresión con la reacción de la viga, σ = R/A.</summary>
    [Fact]
    public void Column_F4_P1_E2()
    {
        var model = Coins.Value;
        var l1 = Level1Solid();
        double reaction = double.Parse(System.Text.RegularExpressions.Regex.Match(l1["E1"].Why, @"reacciones (-?\d+(?:,\d+)?)").Groups[1].Value, SpanishNumbers.Culture);
        var col = new Piece(model, "t_F4-P1_1", 30_000);
        float lo = col.Nodes(p => true).Min(n => col.At(n).Y), hi = col.Nodes(p => true).Max(n => col.At(n).Y);
        float h = (float)col.Mesh.H;
        var foot = col.Nodes(p => p.Y < lo + 0.5f * h);
        var head = col.Nodes(p => p.Y > hi - 0.5f * h);
        col.Fix(foot, Vector3.UnitX);
        col.Fix(foot, Vector3.UnitY);
        col.Fix(foot, Vector3.UnitZ);
        var f = -Vector3.UnitY * (float)(reaction / head.Count);
        var fp = col.ToPart(f);
        foreach (int n in head) col.Problem.AddForce(n, fp.X, fp.Y, fp.Z);
        var s = col.Problem.Solve();
        // σy media en el corte del medio (todos los nodos, no solo la piel) contra R/A con la A llena del corte.
        float mid = (lo + hi) / 2;
        var cut = col.Nodes(p => Math.Abs(p.Y - mid) < 0.5f * h, skin: false);
        double sigma = -cut.Average(n => col.Normal(s, n, Vector3.UnitY));
        var section = MeshSection.Cut(model.MeshOf(col.Part)!, 1, mid, col.Pose);
        double book = reaction / section.A;
        Row("E2", $"compresión con R = {reaction:0.#} N (Pcr {l1["E2"].Allowable * l1["E2"].Target:0} N no se cruza: lineal)", book, sigma, "MPa");
        Assert.InRange(sigma / book, 0.95, 1.05);
    }

    /// <summary>E4, remaches del colgante: el nivel 1 toma τ medio = F/A; el nivel 2 calcula un remache impreso (vástago Ø 4 con caras a 3,2 y ranura de 1,2) a cortante y da el pico.</summary>
    [Fact]
    public void Printed_rivet_in_shear_E4()
    {
        var l1 = Level1Solid()["E4"];
        const double h = 0.2, length = 8;
        var mesh = Voxelizer.Box(20, 20, (int)(length / h), h, (x, y, _) =>
        {
            double u = x - 2, v = y - 2;
            return u * u + v * v > 4 || Math.Abs(v) > 1.6 || Math.Abs(u) < 0.6;
        });
        double area = mesh.Volume / length;
        var p = new FemProblem(mesh, 3500, 0.35);
        // La mitad de abajo, sujeta por la placa (la piel de z < 4); la de arriba empujada en x con la fuerza del más cargado.
        var skin = FemBoundary.Nodes(mesh, Enumerable.Range(0, mesh.Boundary.Length / 3));
        foreach (int n in skin.Where(n => mesh.Node(n).Z < length / 2 - 1e-9)) p.Fix(n);
        var top = skin.Where(n => mesh.Node(n).Z > length / 2 + h).ToList();
        double force = l1.Stress * Formulas.RivetShearArea();
        foreach (int n in top) p.AddForce(n, force / top.Count, 0, 0);
        var s = p.Solve();
        var plane = Enumerable.Range(0, mesh.NodeCount).Where(n => Math.Abs(mesh.Node(n).Z - length / 2) < 1e-9).ToList();
        double mean = plane.Average(n => s.NodeStress[6 * n + 5]), peak = plane.Max(n => Math.Abs(s.NodeStress[6 * n + 5]));
        Row("E4", $"τ medio en el corte (F = {force:0.#} N; vóxeles: A = {area:0.##} mm² frente a {Formulas.RivetShearArea():0.##})", l1.Stress, Math.Abs(mean), "MPa");
        Row("E4", "τ pico en el corte (esquinas de la ranura y borde entre la placa y la carga)", l1.Stress, peak, "MPa");
        // El medio es F/A por equilibrio (con los nodos del corte como muestra); el pico, de 2 a 4 veces en esa geometría.
        Assert.InRange(Math.Abs(mean) / l1.Stress, 0.9, 1.1);
        Assert.InRange(peak / l1.Stress, 2.5, 4);
    }

    /// <summary>E5, bajada del retorno A: σ en la raíz (y = 425,5) con la fuerza de la banda, empotrada por encima de la raíz.</summary>
    [Fact]
    public void Drop_of_return_A_E5()
    {
        var model = Coins.Value;
        var l1 = Level1Solid()["E5"];
        var drop = new Piece(model, "mon_rod_mot_m", 40_000);
        float h = (float)drop.Mesh.H;
        var root = drop.Nodes(p => p.Y > 426);
        Assert.NotEmpty(root);
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }) drop.Fix(root, axis);
        var load = model.Loads.Single(l => l.Id == "A1");
        var dir = Vector3.Normalize(new Vector3(load.Direction.X, load.Direction.Y, load.Direction.Z));
        drop.Load(new Vector3(load.Point.X, load.Point.Y, load.Point.Z), dir * (float)load.Value);
        var s = drop.Problem.Solve();
        // La mayor |σy| en la piel a un vóxel y medio bajo la raíz (fuera de la esquina del empotramiento).
        double sigma = drop.Nodes(p => p.Y < 426 - 1.5f * h && p.Y > 426 - 3f * h).Max(n => Math.Abs(drop.Normal(s, n, Vector3.UnitY)));
        Row("E5", "σ en la raíz de la bajada", l1.Stress, sigma, "MPa");
        Assert.InRange(sigma / l1.Stress, 1.1, 1.5);
    }

    /// <summary>E6, rosca del M3 de empuje: el nivel 1 toma el apoyo lateral F/(d·L); el nivel 2 pone el perno en el agujero (coseno) y da la presión de contacto en la pared.</summary>
    [Fact]
    public void Thread_of_the_tensioner_E6()
    {
        var model = Coins.Value;
        var l1 = Level1Solid()["E6"];
        var part = model.Parts.Single(p => p.Name == "mon_rod_ten_m");
        var check = model.Checks.Single(c => c.Id == "E6");
        var load = model.Loads.Single(l => l.Id == "T1");
        var piece = new Piece(model, "mon_rod_ten_m", 40_000);
        var scene = MechanicsMesh.Build(part, model, MechanicsLibraryTests.Commercials())!;
        var faces = MeshFaces.Segment(scene).Faces;
        // El agujero del M3 (Ø ≈ 2,6 a 3) más cercano al punto de la carga, en el marco de la pieza.
        var point = Vector3.Transform(new Vector3(load.Point.X, load.Point.Y, load.Point.Z), piece.Inverse);
        var hole = faces.Where(f => f.Kind == MateGeometry.Axis && f.Radius > 1.1 && f.Radius < 1.7)
            .MinBy(f => DistanceToAxis(point, f)) ?? throw new InvalidOperationException("no hay agujero de M3");
        var face = FemFace.Of(scene.Positions, scene.Indices, hole.Triangles, 1000);
        var tris = FemBoundary.Select(piece.Mesh, face);
        Assert.NotEmpty(tris);
        var dir = Vector3.Normalize(new Vector3(load.Direction.X, load.Direction.Y, load.Direction.Z)) * (float)load.Value;
        var f = piece.ToPart(dir);
        FemBoundary.Bearing(piece.Problem, tris, (hole.Origin.X, hole.Origin.Y, hole.Origin.Z), (hole.Direction.X, hole.Direction.Y, hole.Direction.Z), (f.X, f.Y, f.Z));
        // Sujeta por lo más lejano del agujero (el tercio de la piel más apartado de su eje).
        var axisPoint = new Vector3((float)hole.Origin.X, (float)hole.Origin.Y, (float)hole.Origin.Z);
        var far = piece.Skin.OrderByDescending(n => DistanceToAxis(new Vector3((float)piece.Mesh.Node(n).X, (float)piece.Mesh.Node(n).Y, (float)piece.Mesh.Node(n).Z), hole)).Take(piece.Skin.Count / 3).ToList();
        foreach (int n in far) piece.Problem.Fix(n);
        var s = piece.Problem.Solve();
        // La presión en la pared: la mayor compresión radial en los nodos del agujero.
        var holeNodes = FemBoundary.Nodes(piece.Mesh, tris);
        double pressure = holeNodes.Max(n =>
        {
            var (x, y, z) = piece.Mesh.Node(n);
            var r = new Vector3((float)x, (float)y, (float)z) - axisPoint;
            var a = Vector3.Normalize(new Vector3((float)hole.Direction.X, (float)hole.Direction.Y, (float)hole.Direction.Z));
            r -= Vector3.Dot(r, a) * a;
            if (r.LengthSquared() == 0) return 0;
            r = Vector3.Normalize(r);
            return -FemSolution.Normal(s.NodeStress.AsSpan(6 * n, 6), r.X, r.Y, r.Z);
        });
        var along = holeNodes.Select(n => { var (x, y, z) = piece.Mesh.Node(n); return Vector3.Dot(new Vector3((float)x, (float)y, (float)z) - axisPoint, Vector3.Normalize(new Vector3((float)hole.Direction.X, (float)hole.Direction.Y, (float)hole.Direction.Z))); }).ToList();
        output.WriteLine(string.Create(SpanishNumbers.Culture, $"E6: agujero de {along.Max() - along.Min():0.#} mm de largo, {tris.Count} triángulos, vóxel {piece.Mesh.H:0.###} mm, F = {load.Value:0.#} N"));
        // La mitad cargada (a menos de 45° de la fuerza), sin las puntas del agujero: la mediana de la compresión radial.
        var fd = Vector3.Normalize(f);
        var a0 = Vector3.Normalize(new Vector3((float)hole.Direction.X, (float)hole.Direction.Y, (float)hole.Direction.Z));
        float lo = along.Min(), hi = along.Max();
        var loaded = holeNodes.Where(n =>
        {
            var (x, y, z) = piece.Mesh.Node(n);
            var r = new Vector3((float)x, (float)y, (float)z) - axisPoint;
            float t = Vector3.Dot(r, a0);
            r -= t * a0;
            return r.LengthSquared() > 0 && Vector3.Dot(Vector3.Normalize(r), fd) > 0.7f && t > lo + 2 * piece.Mesh.H && t < hi - 2 * piece.Mesh.H;
        }).Select(n =>
        {
            var (x, y, z) = piece.Mesh.Node(n);
            var r = new Vector3((float)x, (float)y, (float)z) - axisPoint;
            r = Vector3.Normalize(r - Vector3.Dot(r, a0) * a0);
            return -FemSolution.Normal(s.NodeStress.AsSpan(6 * n, 6), r.X, r.Y, r.Z);
        }).Order().ToList();
        double median = loaded[loaded.Count / 2];
        Row("E6", $"presión en la mitad cargada del agujero, mediana (Ø {2 * hole.Radius:0.##}, {loaded.Count} nodos)", l1.Stress, median, "MPa");
        Row("E6", "presión pico en la pared (esquinas de la escalera y bocas del agujero)", l1.Stress, pressure, "MPa");
        // Con el reparto en coseno el pico teórico es 4/π de la media proyectada; el agujero de Ø 2,55 cabe en unos 4 vóxeles y la
        // presión se concentra en pocos nodos de la escalera: la mediana sale de 2 a 4 veces (experimentos.md §18).
        Assert.InRange(median / l1.Stress, 2.5, 4.5);
    }

    private static float DistanceToAxis(Vector3 p, MeshFace f)
    {
        var o = new Vector3((float)f.Origin.X, (float)f.Origin.Y, (float)f.Origin.Z);
        var d = Vector3.Normalize(new Vector3((float)f.Direction.X, (float)f.Direction.Y, (float)f.Direction.Z));
        var v = p - o;
        return (v - Vector3.Dot(v, d) * d).Length();
    }
}
