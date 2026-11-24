using System.Text;
using Unicomp.Core.Animation;
using Unicomp.Core.Cad;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Collab;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;
using Unicomp.Core.Tests.Cad;

namespace Unicomp.Core.Tests.Collab;

public sealed class ProjectMergeRoundsTests
{
    private static Assembly Clone(Assembly a) => AssemblyJson.Read(AssemblyJson.Write(a));
    private static ProjectSnapshot Snapshot(Assembly a, string code = "") => new(a, code.Length == 0 ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]> { ["codigo/U1/main.ino"] = Encoding.UTF8.GetBytes(code) });
    private static Assembly Simple()
    {
        var a = new Assembly();
        a.Circuit.Components.Add(new("U1", "ESP32_DevKit_38P") { Uid = "micro" });
        a.Circuit.Components.Add(new("R1", "Resistencia_10k", 10000) { Uid = "resistor" });
        a.Layout3D.Placements.Add(new("R1", new Vector3(0, 0, 0)));
        return a;
    }

    [Theory]
    [InlineData("<<<<<<< HEAD\n")]
    [InlineData("=======\n")]
    [InlineData(">>>>>>> otra\n")]
    public void Correction5_markers_in_code_block_acceptance_even_in_an_unchanged_parent(string marker)
    {
        var side = Snapshot(Simple(), marker);
        var merge = new ProjectMerge(side, side, side, EstacionMeteoTests.Catalog);
        Assert.False(merge.CanAccept);
        Assert.Contains("codigo/U1/main.ino", merge.CodeConflicts);
        merge.ResolveCode("codigo/U1/main.ino", MergeChoice.Theirs);
        Assert.False(merge.CanAccept);
    }

    [Fact]
    public void Imported_mesh_survives_merging_and_a_binary_collision_requires_a_choice()
    {
        var b = Simple(); var m = Clone(b); var t = Clone(b);
        const string file = "mecanica/P1.stl";
        foreach (var a in new[] { b, m, t })
            a.Mechanics.Parts.Add(new MechPart("P1", "Soporte", PartKind.Imported) { MeshFile = file });
        b.Mechanics.Meshes[file] = new PartMesh([0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 1, 2]);
        m.Mechanics.Meshes[file] = new PartMesh([0, 0, 0, 2, 0, 0, 0, 1, 0], [0, 1, 2]);
        t.Mechanics.Meshes[file] = b.Mechanics.Meshes[file];
        var library = MechanicsLibraryTests.Commercials();
        var clean = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog, library);
        Assert.True(clean.CanAccept, string.Join(";", clean.Problems.Select(p => p.Message)));
        Assert.True(clean.Snapshot!.Assembly.Mechanics.Meshes.ContainsKey(file));
        Assert.Equal(m.Mechanics.Meshes[file].ToStl("test"), clean.Snapshot.Assembly.Mechanics.Meshes[file].ToStl("test"));
        t.Mechanics.Meshes[file] = new PartMesh([0, 0, 0, 3, 0, 0, 0, 1, 0], [0, 1, 2]);
        var conflict = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog, library);
        Assert.False(conflict.CanAccept);
        conflict.ResolveAsset(Assert.Single(conflict.AssetConflicts), MergeChoice.Theirs);
        Assert.True(conflict.CanAccept);
        using var memory = new MemoryStream();
        UnicompFile.Save(memory, conflict.Snapshot!.Assembly, null);
        Assert.Equal(t.Mechanics.Meshes[file].ToStl("test"), ProjectSnapshot.FromZip(memory.ToArray()).Assembly.Mechanics.Meshes[file].ToStl("test"));
    }

    [Fact]
    public void Moving_two_separate_rods_creates_a_new_mechanical_interference()
    {
        var b = Simple();
        b.Mechanics.Parts.Add(new MechPart("A", "A", PartKind.Stock) { DefinitionId = "pincho-3", MaterialId = "bambu-pincho", Section = new StockSection(SectionShape.Rod, 3), Length = 40 });
        b.Mechanics.Parts.Add(b.Mechanics.Parts[0] with { Id = "B", Name = "B", Pose = MechanicsMesh.PoseOf(10, 0, 0) });
        var m = Clone(b); var t = Clone(b);
        m.Mechanics.Parts[0] = m.Mechanics.Parts[0] with { Pose = MechanicsMesh.PoseOf(4, 0, 0) };
        t.Mechanics.Parts[1] = t.Mechanics.Parts[1] with { Pose = MechanicsMesh.PoseOf(6, 0, 0) };
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog, MechanicsLibraryTests.Commercials());
        Assert.Empty(merge.Document.Conflicts);
        Assert.Contains(merge.Problems, p => p.Id.StartsWith("mecanica:choque:", StringComparison.Ordinal));
        Assert.False(merge.CanAccept);
        merge.ResolveDomain("mechanics", MergeChoice.Mine);
        Assert.True(merge.CanAccept);
    }

    [Fact]
    public void Animation_keys_merge_by_time_in_chronological_order()
    {
        var b = Simple();
        b.Animation = new AnimationModel { Actions = [new AnimAction { Id = "move", Target = "resistor",
            Channels = [new AnimChannel { Property = AnimProperties.Location, Keys = [new(0, 0)] }] }] };
        var m = Clone(b); var t = Clone(b);
        m.Animation!.Actions[0].Channels[0].Keys.Add(new(20, 2));
        t.Animation!.Actions[0].Channels[0].Keys.Add(new(10, 1));
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog);
        Assert.True(merge.CanAccept, string.Join(";", merge.Problems.Select(p => p.Message)));
        Assert.Equal([0L, 10L, 20L], merge.Snapshot!.Assembly.Animation!.Actions[0].Channels[0].Keys.Select(k => k.Time));
    }

    [Fact]
    public void Deleted_sketch_and_new_extrusion_cannot_be_accepted_when_CAD_does_not_regenerate()
    {
        var b = Simple();
        var sketch = new Sketch { Id = "S1" };
        new SketchDraw(sketch).Rect(0, 0, 20, 10);
        b.Mechanics.PartDefinitions.Add(new PartDefinition { Id = "P1", Features =
            [new Feature("F1", FeatureKinds.Sketch) { Sketch = sketch }.WithRefs("plane", TopoRef.Origin("xy"))] });
        var m = Clone(b); var t = Clone(b);
        m.Mechanics.PartDefinitions[0].Features.Clear();
        t.Mechanics.PartDefinitions[0].Insert(new Feature("F2", FeatureKinds.Extrude).With("sketch", "F1").With("distance", "5"));
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog);
        Assert.Empty(merge.Document.Conflicts);
        Assert.Contains(merge.Problems, p => p.Id == "cad:P1:F2");
        Assert.False(merge.CanAccept);
        merge.ResolveDomain("mechanics", MergeChoice.Theirs);
        Assert.True(merge.CanAccept, string.Join(";", merge.Problems.Select(p => p.Message)));
        Assert.NotNull(merge.Snapshot!.Assembly.Mechanics.PartDefinitions[0].Find("F2")!.CreatedAt);
    }

    [Fact]
    public void Different_binary_assets_require_a_choice_and_keep_the_selected_bytes()
    {
        var b = Simple(); var m = Clone(b); var t = Clone(b);
        b.Mechanics.Files["cad/tapa.stl"] = [0];
        m.Mechanics.Files["cad/tapa.stl"] = [1];
        t.Mechanics.Files["cad/tapa.stl"] = [2];
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog);
        Assert.False(merge.CanAccept);
        merge.ResolveAsset(Assert.Single(merge.AssetConflicts), MergeChoice.Theirs);
        Assert.True(merge.CanAccept);
        Assert.Equal([2], merge.Snapshot!.Assembly.Mechanics.Files["cad/tapa.stl"]);
    }

    [Fact]
    public void Deletion_against_moving_the_same_component_is_a_conflict()
    {
        var b = Simple(); var m = Clone(b); var t = Clone(b);
        m.Circuit.Remove("R1"); m.Layout3D.Placements.Clear();
        t.Layout3D.Placements[0] = t.Layout3D.Placements[0] with { Position = new(20, 0, 0) };
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog);
        Assert.Contains(merge.Document.Conflicts, c => c.Message.Contains("Borrado", StringComparison.Ordinal));
        Assert.False(merge.CanAccept);
    }

    [Fact]
    public void Movement_and_value_on_the_same_uid_merge_without_losing_either()
    {
        var b = Simple(); var m = Clone(b); var t = Clone(b);
        m.Layout3D.Placements[0] = m.Layout3D.Placements[0] with { Position = new(20, 0, 0) };
        t.Circuit.Components[1] = t.Circuit.Components[1] with { Value = 2200 };
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog);
        Assert.True(merge.CanAccept, string.Join(";", merge.Problems.Select(p => p.Message)));
        Assert.Equal(2200, merge.Snapshot!.Assembly.Circuit.Component("R1").Value);
        Assert.Equal(20, merge.Snapshot.Assembly.Layout3D.Placements[0].Position.X);
    }

    [Fact]
    public void Two_separately_safe_wires_create_a_short_after_merging()
    {
        var b = Simple(); var m = Clone(b); var t = Clone(b);
        m.Circuit.Wires.Add(new("ana", new("U1", "5V"), new("R1", "1")));
        t.Circuit.Wires.Add(new("luis", new("U1", "GND"), new("R1", "1")));
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog);
        Assert.Empty(merge.Document.Conflicts);
        Assert.Contains(merge.Problems, p => p.Id.StartsWith("corto:", StringComparison.Ordinal));
        Assert.False(merge.CanAccept);
        merge.ResolveDomain("circuit", MergeChoice.Mine);
        Assert.True(merge.CanAccept);
    }

    [Fact]
    public void Replacing_board_and_adding_a_gpio_not_exposed_by_the_S3_is_a_domain_conflict()
    {
        var classic = EstacionMeteoTests.Catalog.Get("ESP32_DevKit_38P");
        var s3 = classic with { Id = "ESP32_S3", Pins = classic.Pins.Where(p => !p.Matches("GPIO34")).ToArray() };
        var catalog = new ComponentCatalog(1, [.. EstacionMeteoTests.Catalog.Components, s3]);
        var b = Simple(); b.Circuit.Components[0] = b.Circuit.Components[0] with { Firmware = "codigo/U1" };
        var m = Clone(b); m.Circuit.Components[0] = m.Circuit.Components[0] with { DefinitionId = s3.Id };
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(Clone(b), "pinMode(34, INPUT);\n"), catalog);
        Assert.Empty(merge.Document.Conflicts);
        Assert.Contains(merge.Problems, p => p.Id == "gpio:micro:34");
        Assert.False(merge.CanAccept);
    }
}
