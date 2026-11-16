using Unicomp.App.Views.Mechanics.Logic;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;

namespace Unicomp.App.Tests.Views;

/// <summary>La lógica del contexto Pieza (C2.9): árbol con los bocetos bajo su operación y la barra de retroceso, inspector, estado y malla.</summary>
public sealed class PartPanelTests
{
    private static PartDefinition Part()
    {
        var p = new PartDefinition { Name = "Caja" };
        p.Features.Add(new Feature("F1", FeatureKinds.Sketch) { Name = "Boceto 1", Sketch = new Sketch() });
        p.Features.Add(new Feature("F2", FeatureKinds.Extrude) { Name = "Extrusión 1" }.With("sketch", "F1").With("distance", "30"));
        p.Features.Add(new Feature("F3", FeatureKinds.Fillet) { Name = "Redondeo 1" }.With("radius", "4"));
        p.Features.Add(new Feature("F4", FeatureKinds.Hole) { Name = "Agujero 1", Suppressed = true }.With("size", "M3").With("type", "countersink"));
        p.Rollback = 3;
        return p;
    }

    private static PartResult Result(params (string Id, FeatureStatus Status, string? Message)[] rows) => new()
    {
        Features = [.. rows.Select(r => new FeatureResult { FeatureId = r.Id, Hash = r.Id, Status = r.Status, Message = r.Message })],
    };

    [Fact]
    public void Tree_hangs_sketches_under_their_operation_and_shows_the_rollback_bar()
    {
        var rows = PartPanel.Tree(Part(), Result(("F1", FeatureStatus.Ok, null), ("F2", FeatureStatus.Ok, null), ("F3", FeatureStatus.Error, "no cabe"), ("F4", FeatureStatus.RolledBack, null)));
        Assert.Equal(["origin", "F2", "F1", "F3", null, "F4"], rows.Select(r => r.FeatureId));
        Assert.Equal(1, rows[2].Depth);
        Assert.Equal("Extrusión 1 · 30", rows[1].Text);
        Assert.Contains("en rojo", rows[3].Text, StringComparison.Ordinal);
        Assert.Equal("no cabe", rows[3].Message);
        Assert.Contains("barra de retroceso", rows[4].Text, StringComparison.Ordinal);
        Assert.Contains("M3 avellanado", rows[5].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_points_to_F4_when_something_is_red()
    {
        var part = Part();
        Assert.Contains("regenerando", PartPanel.Status(part, null), StringComparison.Ordinal);
        Assert.Contains("F4 va a la primera", PartPanel.Status(part, Result(("F3", FeatureStatus.Error, "x"))), StringComparison.Ordinal);
        Assert.Contains("ámbar", PartPanel.Status(part, Result(("F3", FeatureStatus.Warning, "x"))), StringComparison.Ordinal);
        Assert.Contains("todo bien", PartPanel.Status(part, Result(("F3", FeatureStatus.Ok, null))), StringComparison.Ordinal);
    }

    [Fact]
    public void Inspector_offers_the_fields_of_each_kind()
    {
        var part = Part();
        var extrude = PartPanel.Fields(part, part.Find("F2")!, null);
        Assert.Equal("30", extrude.Single(f => f.Key == "distance").Value);
        Assert.Equal(PartFieldKind.Expression, extrude.Single(f => f.Key == "distance").Kind);
        Assert.Contains(("F1", "Boceto 1"), extrude.Single(f => f.Key == "sketch").Choices);
        Assert.Contains(("throughAll", "por todo"), extrude.Single(f => f.Key == "end").Choices);
        var hole = PartPanel.Fields(part, part.Find("F4")!, null);
        Assert.Contains(("M3", "M3"), hole.Single(f => f.Key == "size").Choices);
        Assert.Equal("countersink", hole.Single(f => f.Key == "type").Value);
        foreach (string kind in FeatureKinds.Known)
            Assert.NotNull(PartPanel.Fields(part, new Feature("F9", kind), null));
    }

    [Fact]
    public void Advanced_operations_hang_their_sketches_and_edit_loft_sections()
    {
        // C3: el barrido cuelga su perfil y su trayectoria; el recubrimiento, sus secciones, que se cambian, añaden y quitan.
        var p = new PartDefinition { Name = "Tobera" };
        foreach (var id in new[] { "F1", "F2", "F3" }) p.Features.Add(new Feature(id, FeatureKinds.Sketch) { Name = "Boceto " + id[1..], Sketch = new Sketch() });
        p.Features.Add(new Feature("F4", FeatureKinds.Sweep) { Name = "Barrido 1" }.With("sketch", "F1").With("path", "F2").With("mode", "helix").With("pitch", "4"));
        p.Features.Add(new Feature("F5", FeatureKinds.Loft) { Name = "Recubrimiento 1" }.With("sections", "F1,F3"));
        var rows = PartPanel.Tree(p, null);
        Assert.Equal(["origin", "F4", "F1", "F2", "F5", "F3", null], rows.Select(r => r.FeatureId));
        Assert.Equal("Barrido 1 · helicoidal, paso 4", rows[1].Text);
        Assert.Contains("2 secciones", rows[4].Text, StringComparison.Ordinal);

        var loft = p.Find("F5")!;
        var fields = PartPanel.Fields(p, loft, null);
        Assert.Equal(["sections#0", "sections#1", "sections#2"], fields.Where(f => f.Key.StartsWith("sections#", StringComparison.Ordinal)).Select(f => f.Key));
        Assert.Equal("Añadir sección", fields.Single(f => f.Key == "sections#2").Label);
        Assert.Equal(("sections", "F1,F3,F2"), PartPanel.ParamFor(loft, "sections#2", "F2"));
        Assert.Equal(("sections", "F2,F3"), PartPanel.ParamFor(loft, "sections#0", "F2"));
        Assert.Equal(("sections", "F3"), PartPanel.ParamFor(loft, "sections#0", ""));
        Assert.Equal(("distance", "5"), PartPanel.ParamFor(loft, "distance", "5"));
        Assert.Contains(("modeled", "modelada (ISO 68-1)"), PartPanel.Fields(p, new Feature("F6", FeatureKinds.Hole), null).Single(f => f.Key == "thread").Choices);
        Assert.Equal((PickKind.Face, true), PartPanel.PickFor(new Feature("F7", FeatureKinds.Combine), "bodies"));
        // Un cuerpo elegido por una cara que no es la de la lista se ve como elegido, no como vacío.
        var lid = TopoRef.OfBody(new TopoRef { Feature = "F9", Role = "split", Entity = "above" });
        var bodiesField = PartPanel.Fields(p, new Feature("F7", FeatureKinds.MoveBody).WithRefs("bodies", lid), null, null, [(TopoRef.OfBody(new TopoRef { Feature = "F1", Role = "cap-end" }), "Cuerpo 1")]).Single(f => f.Key == "bodies");
        Assert.Equal(PartPanel.Key(lid), bodiesField.Value);
        Assert.Equal(2, bodiesField.Choices.Count);
        Assert.Equal((PickKind.Edge, true), PartPanel.PickFor(new Feature("F8", FeatureKinds.Sweep), "pathEdges"));
        Assert.Equal("Partir 1 · corte (abajo)", PartPanel.Describe(new TopoName("F9", "split", "below"), new PartDefinition { Features = [new Feature("F9", FeatureKinds.Split) { Name = "Partir 1" }] }));
    }

    [Fact]
    public void Reference_keys_round_trip()
    {
        var r = TopoRef.Origin("xz");
        Assert.Equal("origin/xz", PartPanel.Key(r));
        Assert.Equal(r, PartPanel.FromKey("origin/xz", []));
        var face = new TopoRef { Feature = "F2", Role = "side", Entity = "S1.L1" };
        Assert.Equal(face, PartPanel.FromKey(PartPanel.Key(face), [(face, "Extrusión 1 · lado S1.L1")]));
        var body = TopoRef.OfBody(face);
        Assert.StartsWith("cuerpo de ", PartPanel.Key(body), StringComparison.Ordinal);
        Assert.Same(body, PartPanel.FromKey(PartPanel.Key(body), [(face, "cara"), (body, "Cuerpo 1")]));
    }

    [Fact]
    public void Kernel_mesh_goes_to_the_viewer_in_metres_with_y_up()
    {
        // Un triángulo en z = 10 mm con la normal hacia +z (arriba en el CAD).
        var mesh = new SolidMesh([0, 0, 10, 1000, 0, 10, 0, 1000, 10], [0, 0, 1, 0, 0, 1, 0, 0, 1], [0, 1, 2], [1]);
        var m = PartPanel.ToMesh(mesh);
        static void Near(System.Numerics.Vector3 expected, System.Numerics.Vector3 actual) => Assert.True(System.Numerics.Vector3.Distance(expected, actual) < 1e-6f, $"{expected} != {actual}");
        Near(new(0, 0.01f, 0), m.Positions[0]);
        Near(new(1, 0.01f, 0), m.Positions[1]);
        Near(new(0, 0.01f, -1), m.Positions[2]);
        Assert.Equal(new System.Numerics.Vector3(0, 1, 0), m.Normals[0]);
        // El giro conserva el sentido de los triángulos: la normal geométrica sigue a la de los vértices.
        var n = System.Numerics.Vector3.Cross(m.Positions[1] - m.Positions[0], m.Positions[2] - m.Positions[0]);
        Assert.True(n.Y > 0);
    }

    [Fact]
    public void Picking_in_3D_knows_what_to_pick_and_lists_add_or_remove()
    {
        var fillet = new Feature("F3", FeatureKinds.Fillet);
        Assert.Equal((PickKind.Edge, true), PartPanel.PickFor(fillet, "edges"));
        Assert.Equal((PickKind.Vertex, true), PartPanel.PickFor(new Feature("F5", FeatureKinds.Plane), "points"));
        Assert.Equal((PickKind.Vertex, false), PartPanel.PickFor(new Feature("F6", FeatureKinds.Extrude).With("end", "upToVertex"), "upTo"));
        Assert.Equal((PickKind.Face, false), PartPanel.PickFor(new Feature("F6", FeatureKinds.Extrude).With("end", "upToFace"), "upTo"));
        Assert.Equal((PickKind.Vertex, false), PartPanel.PickFor(new Feature("F7", FeatureKinds.Point), "ref"));
        Assert.Equal((PickKind.Edge, false), PartPanel.PickFor(new Feature("F8", FeatureKinds.Axis), "ref"));
        var a = new TopoRef { Faces = [new TopoRef { Feature = "F2", Role = "cap-end" }, new TopoRef { Feature = "F2", Role = "side", Entity = "S1.L1" }] };
        var b = new TopoRef { Faces = [new TopoRef { Feature = "F2", Role = "cap-end" }, new TopoRef { Feature = "F2", Role = "side", Entity = "S1.L2" }] };
        fillet = fillet.WithRefs("edges", PartPanel.WithPicked(fillet, "edges", a, multi: true));
        fillet = fillet.WithRefs("edges", PartPanel.WithPicked(fillet, "edges", b, multi: true));
        Assert.Equal(2, fillet.RefList("edges").Count);
        fillet = fillet.WithRefs("edges", PartPanel.WithPicked(fillet, "edges", a, multi: true));
        Assert.Equal([b], fillet.RefList("edges"));
        Assert.Equal([a], PartPanel.WithPicked(fillet, "edges", a, multi: false));
    }

    [Fact]
    public void The_viewer_ray_goes_back_to_part_millimetres_through_the_instance_pose()
    {
        // La instancia está en (100, 0, 50) mm del montaje y girada 90° alrededor del eje vertical del visor.
        var q = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitY, MathF.PI / 2);
        var pose = new Unicomp.Core.Mechanics.Pose(new Unicomp.Core.Geometry.Vector3(100, 0, 50), q.X, q.Y, q.Z, q.W);
        // El punto (20, 15, 30) mm de la pieza en el visor, y un rayo que baja hacia él.
        var world = Unicomp.Core.Mechanics.MechanicsMesh.World(pose);
        var target = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(20, 30, -15) * 0.001f, world);
        var ray = new Unicomp.Core.Geometry.Ray(target + System.Numerics.Vector3.UnitY, -System.Numerics.Vector3.UnitY);
        var (origin, direction) = PartPanel.ToPart(ray, pose);
        Assert.Equal(20, origin.X, 3);
        Assert.Equal(15, origin.Y, 3);
        Assert.Equal(1030, origin.Z, 2);
        Assert.Equal(-1, direction.Z, 6);
    }
}
