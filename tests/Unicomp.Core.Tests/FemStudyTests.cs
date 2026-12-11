// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Mechanics.Fem;
using Unicomp.Core.Serialization;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>Estudios de elementos finitos sobre piezas del montaje (ronda M4.3–M4.4): caras elegidas, criterio, mapa y archivo.</summary>
public class FemStudyTests
{
    /// <summary>Una barra de acero de 100 × 10 × 10 mm importada, girada 90° en el ensamble (su x va a −z).</summary>
    private static MechanicsModel Bar()
    {
        var soup = new List<float>();
        void Quad(GVec a, GVec b, GVec c, GVec d)
        {
            foreach (var p in new[] { a, b, c, a, c, d }) soup.AddRange([p.X, p.Y, p.Z]);
        }
        GVec P(int i) => new((i & 1) * 100, (i >> 1 & 1) * 10, (i >> 2 & 1) * 10);
        Quad(P(0), P(4), P(6), P(2));
        Quad(P(1), P(3), P(7), P(5));
        Quad(P(0), P(1), P(5), P(4));
        Quad(P(2), P(6), P(7), P(3));
        Quad(P(0), P(2), P(3), P(1));
        Quad(P(4), P(5), P(7), P(6));
        var mesh = PartMesh.FromSoup(soup.ToArray());
        Assert.True(mesh.IsClosed);
        var model = new MechanicsModel();
        model.Meshes["mecanica/P1.stl"] = mesh;
        model.Parts.Add(new MechPart("P1", "Barra", PartKind.Imported, MechanicsMesh.PoseOf(0, 50, 0, (System.Numerics.Vector3.UnitY, 90)))
        {
            MaterialId = "acero-1020-hr", MeshFile = "mecanica/P1.stl", Process = Process.Bought,
        });
        return model;
    }

    private static FemStudy Cantilever(double force) => new("F1", "Voladizo", "P1")
    {
        SelfWeight = false,
        MaxNodes = 6000,
        Conditions =
        [
            new FemCondition("C1", FemConditionKind.Fixed, new MateRef("P1", MateGeometry.Plane, new Point3d(0, 5, 5), new Point3d(-1, 0, 0)) { Face = "base" }),
            // −y del ensamble: el giro alrededor de y no la cambia.
            new FemCondition("C2", FemConditionKind.Force, new MateRef("P1", MateGeometry.Plane, new Point3d(100, 5, 5), new Point3d(1, 0, 0)) { Face = "punta" })
            { Value = force, Direction = new GVec(0, -1, 0) },
        ],
    };

    /// <summary>Calcular esfuerzos enseña su avance (diseno-progreso.md): las fases en orden, con el residuo del gradiente conjugado como avance de la última.</summary>
    [Fact]
    public void A_study_reports_its_phases_with_growing_percentages()
    {
        using var progress = new Unicomp.Core.Progress.OperationProgress("Calculando", [new("fem.preparar", "preparando", 1), new("fem.voxelizar", "voxelizando", 3), new("fem.ensamblar", "ensamblando", 2), new("fem.resolver", "resolviendo", 5)]);
        var seen = new List<(string Key, double Fraction)>();
        progress.Changed += () => { var s = progress.Snapshot(); lock (seen) seen.Add((s.PhaseKey, s.Fraction!.Value)); };
        FemStudyRunner.Run(Bar(), Cantilever(100), MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials(), progress: progress);
        progress.Finish(true);
        (string Key, double Fraction)[] steps;
        lock (seen) steps = [.. seen];
        Assert.Equal(steps.Select(s => s.Fraction).Order(), steps.Select(s => s.Fraction));
        Assert.True(steps.Select(s => s.Fraction).Distinct().Count() >= 4);
        Assert.Equal(1.0, steps[^1].Fraction);
        Assert.Equal(["fem.preparar", "fem.voxelizar", "fem.ensamblar", "fem.resolver"], steps.Select(s => s.Key).Where(k => k.Length > 0).Distinct());
    }

    [Fact]
    public void A_cantilever_study_bends_like_the_beam_and_reports_its_worst_node_at_the_root()
    {
        var model = Bar();
        var run = FemStudyRunner.Run(model, Cantilever(100), MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        double book = 100 * Math.Pow(100, 3) / (3 * 200_000 * Math.Pow(10, 4) / 12);
        // Del orden de la viga: el paso automático no divide los 10 mm (la escalera deja la sección un poco menor) y hay pocas capas.
        Assert.InRange(run.MaxDisplacement, 0.5 * book, 1.15 * book);
        // σ = M·c/I = 100·100·5/833 = 60 MPa en la raíz; el peor nodo está en la raíz (x de la pieza ≈ 0), que en el ensamble es z ≈ 0.
        Assert.InRange(run.MaxVonMises, 30, 120);
        Assert.InRange(run.Solution.Mesh.Node(run.WorstNode).X, -0.01, 15);
        Assert.InRange(run.WorstPoint.Z, -15, 0.01);
        Assert.Equal(StrengthChecks.DuctileTarget, run.Target);
        Assert.Contains("von Mises contra Sy", run.Criterion, StringComparison.Ordinal);
        Assert.InRange(run.Fs, 1.5, 10);
        Assert.Contains(run.Lines(), l => l.StartsWith("σ de von Mises máxima", StringComparison.Ordinal));
        Assert.Contains(run.Lines(), l => l.Contains("no bloquea", StringComparison.Ordinal));
        // Más carga, menos FS: la solución es lineal.
        var twice = FemStudyRunner.Run(model, Cantilever(200), MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        Assert.Equal(run.Fs / 2, twice.Fs, 3);
    }

    [Fact]
    public void The_map_colors_every_vertex_from_blue_to_red_and_deforms_on_request()
    {
        var run = FemStudyRunner.Run(Bar(), Cantilever(100), MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        var (mesh, min, max) = run.ColoredMesh(FemField.VonMises);
        // La caja tiene vértices solo en las puntas: el mapa la parte para que el color de la mitad salga de la mitad, no de interpolar las puntas.
        Assert.DoesNotContain(run.SourceMesh.Positions, p => p.X is > 0.04f and < 0.06f);
        var middle = Enumerable.Range(0, mesh.Positions.Count).Where(i => mesh.Positions[i].X is > 0.045f and < 0.055f && mesh.Positions[i].Y < 1e-6).ToArray();
        Assert.NotEmpty(middle);
        foreach (int i in middle)
        {
            var p = mesh.Positions[i] * 1000;
            var expected = FemRun.Ramp((run.Solution.VonMisesAt(p.X, p.Y, p.Z) - min) / (max - min));
            Assert.True((expected - mesh.Colors[i]).Length() < 1e-4, $"vértice {i} en x = {p.X} mm");
        }
        Assert.True(max > min);
        Assert.Equal(run.MaxVonMises, max, 9);
        // La raíz (x = 0) sale más roja que la punta.
        int root = Enumerable.Range(0, mesh.Positions.Count).First(i => mesh.Positions[i].X < 1e-6 && mesh.Positions[i].Y < 1e-6);
        int tip = Enumerable.Range(0, mesh.Positions.Count).First(i => mesh.Positions[i].X > 0.0999);
        Assert.True(mesh.Colors[root].X > mesh.Colors[tip].X);
        Assert.Equal(FemRun.Ramp(0), new System.Numerics.Vector4(0.1f, 0.25f, 0.95f, 1));
        Assert.Equal(FemRun.Ramp(1), new System.Numerics.Vector4(0.95f, 0.15f, 0.1f, 1));
        double scale = run.AutoDeformScale();
        var (bent, _, _) = run.ColoredMesh(FemField.Displacement, scale);
        // La punta baja el 5 % de la diagonal de la pieza (≈ 5 mm).
        Assert.InRange(mesh.Positions[tip].Y - bent.Positions[tip].Y, 0.003f, 0.0065f);
        Assert.Equal(24, run.Marker().Positions.Count);
    }

    /// <summary>
    /// El estudio de la autoprueba (la viga t_P1-P2_2 de las monedas, empotrada en una punta, apoyada en la otra y con 20 N arriba, por sus
    /// caras de malla): el mapa usa toda la escala, no un solo color.
    /// </summary>
    [Fact]
    public void The_coin_beam_map_spans_the_whole_ramp()
    {
        string path = Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "guias", CoinsMechanics.File);
        using var stream = File.OpenRead(path);
        var model = UnicompFile.Load(stream).Mechanics;
        var tube = model.Parts.Single(p => p.Name == "t_P1-P2_2");
        var mesh = MechanicsMesh.Build(tube, model, MechanicsLibraryTests.Commercials())!;
        var faces = MeshFaces.Segment(mesh).Faces;
        var size = mesh.Max - mesh.Min;
        var axis = size.X >= size.Y && size.X >= size.Z ? System.Numerics.Vector3.UnitX : size.Y >= size.Z ? System.Numerics.Vector3.UnitY : System.Numerics.Vector3.UnitZ;
        static System.Numerics.Vector3 V(Point3d p) => new((float)p.X, (float)p.Y, (float)p.Z);
        var planes = faces.Where(f => f.Kind == MateGeometry.Plane && !f.Rough).ToList();
        var ends = planes.Where(f => Math.Abs(System.Numerics.Vector3.Dot(V(f.Direction), axis)) > 0.99f).OrderBy(f => System.Numerics.Vector3.Dot(V(f.Origin), axis)).ToList();
        var world = MechanicsMesh.World(tube.Pose);
        var top = planes.MaxBy(f => System.Numerics.Vector3.TransformNormal(V(f.Direction), world).Y * f.Area)!;
        var study = new FemStudy("F1", "Viga", tube.Id)
        {
            MaxNodes = 20_000,
            Conditions =
            [
                new FemCondition("C1", FemConditionKind.Fixed, MeshFaces.Ref(tube.Id, ends[0])!),
                new FemCondition("C2", FemConditionKind.Slider, MeshFaces.Ref(tube.Id, ends[^1])!),
                new FemCondition("C3", FemConditionKind.Force, MeshFaces.Ref(tube.Id, top)!) { Value = 20, Direction = new GVec(0, -1, 0) },
            ],
        };
        var run = FemStudyRunner.Run(model, study, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        var (map, min, max) = run.ColoredMesh(FemField.VonMises);
        var bands = new int[5];
        foreach (var c in map.Colors)
            bands[Enumerable.Range(0, 5).MinBy(i => (FemRun.Ramp(i / 4.0) - c).LengthSquared())]++;
        string text = string.Join(", ", bands);
        Assert.True(bands.Count(b => b > 0) >= 3, $"el mapa usa {text} vértices por banda (de azul a rojo); σ de {min:0.###} a {max:0.###}");
    }

    /// <summary>
    /// Rehacer las caras sin que cambien deja el mismo estudio (antes MateRefresh lo cambiaba por una copia en cada vuelta del panel y la
    /// pestaña daba el resultado por viejo y quitaba el mapa); si la cara se mueve, el estudio sí cambia.
    /// </summary>
    [Fact]
    public void Refreshing_unchanged_faces_keeps_the_same_study()
    {
        var model = Bar();
        model.FemStudies.Add(Cantilever(100) with { Conditions = [.. Cantilever(100).Conditions.Select(c => c with { Face = c.Face with { MeshFace = 1 } })] });
        var study = model.FemStudies[0];
        Assert.Equal(0, MateRefresh.Apply(model, r => r with { }));
        Assert.Same(study, model.FemStudies[0]);
        Assert.Equal(2, MateRefresh.Apply(model, r => r with { Origin = new Point3d(r.Origin.X + 1, r.Origin.Y, r.Origin.Z) }));
        Assert.NotSame(study, model.FemStudies[0]);
    }

    [Fact]
    public void A_study_without_enough_supports_says_so()
    {
        var study = Cantilever(100) with { Conditions = [Cantilever(100).Conditions[1]] };
        var ex = Assert.Throws<InvalidOperationException>(() => FemStudyRunner.Run(Bar(), study, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()));
        Assert.Contains("no está sujeta", ex.Message, StringComparison.Ordinal);
        var lost = Cantilever(100) with { Conditions = [Cantilever(100).Conditions[0] with { Face = Cantilever(100).Conditions[0].Face with { Lost = true } }] };
        Assert.Contains("ya no está", Assert.Throws<InvalidOperationException>(() => FemStudyRunner.Run(Bar(), lost, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials())).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Studies_go_and_come_back_in_montaje_json_and_a_null_list_is_refused()
    {
        var a = new Assembly { Mechanics = Bar() };
        a.Mechanics.FemStudies.Add(Cantilever(100) with { Duration = LoadDuration.ShortTerm });
        string json = AssemblyJson.Write(a);
        var back = AssemblyJson.Read(json).Mechanics.FemStudies.Single();
        Assert.Equal(LoadDuration.ShortTerm, back.Duration);
        Assert.Equal(FemConditionKind.Force, back.Conditions[1].Kind);
        Assert.Equal(-1, back.Conditions[1].Direction.Y);
        Assert.Equal("punta", back.Conditions[1].Face.Face);
        Assert.Equal(json, AssemblyJson.Write(AssemblyJson.Read(json)));
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(json.Replace("\"conditions\": [", "\"conditions\": null, \"x\": [", StringComparison.Ordinal)));
    }
}
