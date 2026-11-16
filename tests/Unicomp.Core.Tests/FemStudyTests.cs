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
        Assert.Equal(run.SourceMesh.Positions.Count, mesh.Positions.Count);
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
