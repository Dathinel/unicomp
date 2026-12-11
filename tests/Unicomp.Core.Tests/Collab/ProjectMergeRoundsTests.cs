// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using System.Text.Json.Nodes;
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
    [InlineData("// ======= Inicialización =======\n")]
    [InlineData("const char *s = \"<<<<<<< ======= >>>>>>>\";\n")]
    [InlineData("<<<<<<< HEAD\na\n=======\nb\n>>>>>>> otra\n")]
    public void Correction6_code_not_reported_by_git_is_not_a_marker_conflict(string code)
    {
        var side = Snapshot(Simple(), code);
        var merge = new ProjectMerge(side, side, side, EstacionMeteoTests.Catalog);
        Assert.True(merge.CanAccept);
        Assert.Empty(merge.CodeConflicts);
    }

    [Fact]
    public void Correction6_all_component_links_keep_the_Uid_when_a_name_is_reused()
    {
        var a = Simple();
        a.Mechanics.Loads.Add(new MechLoad("load", LoadKind.Mass, 1) { BodyReference = "U1" });
        a.Mechanics.Bodies.Add(new("U1"));
        a.Circuit.Wires.Add(new("wire", new("U1", "GND"), new("R1", "1")));
        a.Layout3D.Placements.Add(new("U1", new Vector3(0, 0, 0)));
        var root = (JsonObject)JsonNode.Parse(AssemblyJson.Write(a))!;
        var slots = ComponentReferences.Slots(root).Where(s => s.Owner[s.Key + "Uid"]?.GetValue<string>() == "micro").ToArray();
        Assert.True(slots.Length >= 4);
        root["circuit"]!["components"]![0]!["reference"] = "U3";
        root["circuit"]!["components"]![1]!["reference"] = "U1";
        var reloaded = AssemblyJson.Read(root.ToJsonString());
        Assert.Equal("U3", Assert.Single(reloaded.Mechanics.Loads).BodyReference);
        Assert.Equal("U3", Assert.Single(reloaded.Mechanics.Bodies).Reference);
        Assert.Equal("U3", Assert.Single(reloaded.Circuit.Wires).A.Component);
        Assert.Contains(reloaded.Layout3D.Placements, p => p.Reference == "U3");
        // También el borrado: R1 no hereda los enlaces del Uid eliminado aunque ahora se llame U1.
        ((JsonArray)root["circuit"]!["components"]!).RemoveAt(0);
        reloaded = AssemblyJson.Read(root.ToJsonString());
        Assert.NotEqual("U1", Assert.Single(reloaded.Mechanics.Loads).BodyReference);
        Assert.Contains(ProjectMerge.Check(new(reloaded, new Dictionary<string, byte[]>()), EstacionMeteoTests.Catalog),
            p => p.Domain == "mechanics");
    }

    [Fact]
    public void Correction6_duplicate_labels_are_validation_problems_not_dictionary_errors()
    {
        var b = new Assembly();
        var m = new Assembly();
        var t = new Assembly();
        m.Circuit.Components.Add(new("R1", "Resistencia_10k", 10000) { Uid = "mine" });
        t.Circuit.Components.Add(new("R1", "Resistencia_10k", 10000) { Uid = "theirs" });
        var working = Clone(m);
        working.Circuit.Components.Add(t.Circuit.Components[0]);
        var merge = new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog, working: Snapshot(working));
        Assert.False(merge.CanAccept);
        Assert.Equal(2, merge.Snapshot!.Assembly.Circuit.Components.Count);
        Assert.Contains(merge.Problems, p => p.Id == "nombre:R1");
    }

    [Fact]
    public void Correction6_legacy_working_reference_without_Uid_cannot_guess_a_reused_name()
    {
        var b = Simple();
        var m = Clone(b);
        m.Circuit.Components[0] = m.Circuit.Components[0] with { Reference = "U3" };
        m.Circuit.Components[1] = m.Circuit.Components[1] with { Reference = "U1" };
        var t = Clone(b);
        t.Mechanics.Loads.Add(new MechLoad("load", LoadKind.Mass, 1) { BodyReference = "U1" });
        var working = Clone(m);
        working.Mechanics.Loads.Add(t.Mechanics.Loads[0]);
        Assert.Throws<IOException>(() => new ProjectMerge(Snapshot(b), Snapshot(m), Snapshot(t), EstacionMeteoTests.Catalog, working: Snapshot(working)));
    }

    [Theory]
    [InlineData("<<<<<<< HEAD\na\n=======\nb\n>>>>>>> otra\n", true)]
    [InlineData("<<<<<<< HEAD\r\na\r\n=======\r\nb\r\n>>>>>>> otra\r\n", true)]
    [InlineData("<<<<<<< HEAD\n", false)]
    [InlineData("=======\n", false)]
    [InlineData(">>>>>>> otra\n", false)]
    [InlineData("=======\n<<<<<<< HEAD\n>>>>>>> otra\n", false)]
    [InlineData("// <<<<<<< HEAD\n// =======\n// >>>>>>> otra\n", false)]
    [InlineData("<<<<<<<HEAD\n=======\n>>>>>>>otra\n", false)]
    [InlineData("<<<<<<< HEAD\n========\n>>>>>>> otra\n", false)]
    public void Correction6_only_complete_ordered_line_markers_in_git_conflicts_block(string marker, bool conflict)
    {
        var side = Snapshot(Simple(), marker);
        var merge = new ProjectMerge(side, side, side, EstacionMeteoTests.Catalog,
            gitConflicts: new HashSet<string>(StringComparer.Ordinal) { "codigo/U1/main.ino" });
        Assert.Equal(!conflict, merge.CanAccept);
        Assert.Equal(conflict, merge.CodeConflicts.Contains("codigo/U1/main.ino"));
        if (conflict)
        {
            merge.ResolveCode("codigo/U1/main.ino", MergeChoice.Theirs);
            Assert.False(merge.CanAccept);
        }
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
