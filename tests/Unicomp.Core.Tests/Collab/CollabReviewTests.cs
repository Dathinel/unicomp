// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Animation;
using Unicomp.Core.Cad;
using Unicomp.Core.Circuit;
using Unicomp.Core.Collab;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Hallazgos de la revisión de Devin sobre E1 y E2 (22-nov): cada prueba fallaba con el código de antes del arreglo.</summary>
public sealed class CollabReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1r-" + Guid.NewGuid().ToString("N"));
    private static readonly TeamIdentity Ana = TeamIdentity.From("Ana", null, null)!;
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, byte[]> NoCode = [];

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static Assembly Station()
    {
        var assembly = new Assembly { Circuit = EstacionMeteoTests.Estacion() };
        AutoPlace3D.Fill(assembly.Circuit, assembly.Layout3D, EstacionMeteoTests.Catalog);
        assembly.Circuit.EnsureUids();
        string id = assembly.Mechanics.AddModeledPart("Caja", null, 3);
        var definition = assembly.Mechanics.FindDefinition(id)!;
        definition.Features.Add(new Feature("F1", "Fillet") { Name = "Redondeo 1", Params = new Dictionary<string, string> { ["radius"] = "2" } });
        definition.Features.Add(new Feature("F2", "Chamfer") { Name = "Chaflán 1", Params = new Dictionary<string, string> { ["d"] = "1" } });
        return assembly;
    }

    private static Assembly Clone(Assembly a) => AssemblyJson.Read(AssemblyJson.Write(a));

    private static List<ProjectChange> Diff(Assembly a, Assembly b) => ProjectDiff.Compare(new ProjectSnapshot(a, NoCode), new ProjectSnapshot(b, NoCode));

    [Fact]
    public void M1_an_operation_that_gains_a_sketch_is_listed_instead_of_throwing()
    {
        var before = Station();
        var after = Clone(before);
        var f = after.Mechanics.PartDefinitions[0].Features;
        f[0] = f[0] with { Sketch = new Sketch() };
        Assert.Equal("Caja › Redondeo 1: boceto nuevo", Assert.Single(Diff(before, after)).Text);
        Assert.Equal("Caja › Redondeo 1: sin boceto", Assert.Single(Diff(after, before)).Text);
    }

    [Fact]
    public void M2_a_version_index_with_a_null_note_reads_as_empty()
    {
        string folder = Path.Combine(_root, "p");
        Directory.CreateDirectory(Path.Combine(folder, ProjectHistory.Folder));
        File.WriteAllText(Path.Combine(folder, ProjectHistory.Folder, "versiones.json"),
            "{\"versions\":[{\"number\":1,\"name\":\"a\",\"author\":\"Ana\",\"color\":\"#2F6FDE\",\"time\":\"2026-11-22T10:00:00+00:00\",\"note\":null,\"file\":\"v0001.unicomp\"}]}");
        Assert.Equal("", Assert.Single(ProjectHistory.List(folder)).Note);
        File.WriteAllText(Path.Combine(folder, ProjectHistory.Folder, "versiones.json"), "{\"versions\":[{\"number\":1,\"name\":\"a\",\"author\":null}]}");
        Assert.Throws<InvalidDataException>(() => ProjectHistory.List(folder));
    }

    [Fact]
    public void M3_and_B10_a_longer_alias_and_a_differently_cased_author_are_not_mentions()
    {
        var file = new CommentFile();
        var anaMaria = TeamIdentity.From("Ana María", null, null)!;
        file.Add(CommentAnchor.Project, "Proyecto", "Hola", anaMaria, Now);
        file.Add(CommentAnchor.Project, "Proyecto", "Mira esto, @Ana María", Ana, Now);
        Assert.Empty(file.Mentioning("Ana"));
        Assert.Single(file.Mentioning("Ana María"));
        file.Add(CommentAnchor.Project, "Proyecto", "me apunto yo, @Ana", TeamIdentity.From("ana", null, null)!, Now);
        Assert.Empty(file.Mentioning("Ana"));
        file.Add(CommentAnchor.Project, "Proyecto", "(@ana) ¿lo ves?", anaMaria, Now);
        Assert.Single(file.Mentioning("Ana"));
    }

    [Fact]
    public void M4_animation_target_extrapolation_cameras_and_moved_keys_are_listed()
    {
        var before = Station();
        string r1 = before.Circuit.Components[0].Uid, r2 = before.Circuit.Components[1].Uid;
        before.Animation = new AnimationModel
        {
            Actions = { new AnimAction { Id = "a1", Target = r1, Channels = { new AnimChannel { Property = AnimProperties.Location, Keys = { new AnimKey(0, 0), new AnimKey(1000, 1) } } } } },
            Cameras = { new AnimCamera { Id = "c1", Name = "Cámara 1" } },
        };
        var after = Clone(before);
        after.Animation!.Actions[0].Target = r2;
        after.Animation.Actions[0].Channels[0].Extrapolation = Extrapolation.Linear;
        after.Animation.Actions[0].Channels[0].Keys[1] = new AnimKey(2000, 1);
        after.Animation.Cameras[0].Name = "Cenital";
        var texts = Diff(before, after).Select(c => c.Text).ToList();
        Assert.Contains(texts, t => t.StartsWith("La animación de ", StringComparison.Ordinal) && t.EndsWith(" pasa a " + after.Circuit.ByUid(r2)!.Reference, StringComparison.Ordinal));
        Assert.Contains(texts, t => t.Contains("1 movidas en el tiempo", StringComparison.Ordinal) && t.Contains("cambia extrapolación", StringComparison.Ordinal));
        Assert.Contains("Cámara Cenital: cambia name", texts);
    }

    [Fact]
    public void M5_returning_a_part_leaves_its_wires_and_symbols_as_in_the_version()
    {
        var version = Clone(Station());
        var views = new CircuitViews(EstacionMeteoTests.Catalog, Clone(version));
        views.SetNotes("U1", null); // reconciliado como la app
        version = Clone(views.Assembly);
        string uid = views.Circuit.Component("NTC1").Uid;
        var first = views.Circuit.Wires.First(w => w.A.Component == "NTC1" || w.B.Component == "NTC1");
        views.Disconnect(first.Id);
        views.Connect(new PinRef("NTC1", "2"), new PinRef("U1", "8"));
        Assert.NotEmpty(Diff(version, views.Assembly));

        views.RestoreComponent(version, uid);
        Assert.Empty(Diff(version, views.Assembly));
    }

    [Fact]
    public void M6_a_part_whose_hole_is_taken_comes_back_loose()
    {
        var version = Clone(Station());
        var views = new CircuitViews(EstacionMeteoTests.Catalog, Clone(version));
        var placed = version.Layout3D.Placements.First(p => p.Anchor is not null);
        string uid = version.Circuit.Component(placed.Reference).Uid;
        views.RemoveComponent(placed.Reference);
        // Otra pieza en su mismo sitio.
        string other = views.AddComponent("Resistencia_10k", anchor3D: placed.Anchor);
        Assert.Equal(placed.Anchor, views.Layout.PlacementOf(other)?.Anchor);

        views.RestoreComponent(version, uid);
        var back = views.Layout.PlacementOf(placed.Reference)!;
        Assert.Null(back.Anchor);
        Assert.Equal(placed.Position, back.Position);
        Assert.Contains("suelta", views.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public async Task M7_writing_waits_for_a_reader_and_leaves_no_temporary_files()
    {
        string folder = Path.Combine(_root, "q");
        ProjectComments.Change(folder, f => f.Add(CommentAnchor.Project, "Proyecto", "uno", Ana, Now));
        string path = Path.Combine(folder, "equipo", "comentarios.json");
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Run(async () =>
        {
            await Task.Delay(150);
            reader.Dispose();
        });
        ProjectComments.Change(folder, f => f.Add(CommentAnchor.Project, "Proyecto", "dos", Ana, Now));
        await release;
        Assert.Equal(2, ProjectComments.Load(folder).Threads.Count);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(folder, "equipo"), "*.unicomp-tmp"));
    }

    [Fact]
    public void B1_B11_and_B13_name_whole_nets_and_tiny_moves_are_listed()
    {
        var before = new Assembly();
        foreach (var r in new[] { "R1", "R2" }) before.Circuit.Components.Add(new ComponentInstance(r, "Resistencia_10k"));
        before.Circuit.EnsureUids();
        before.Mechanics.Parts.Add(new Mechanics.MechPart("M1", "Tapa", Mechanics.PartKind.Commercial));
        var after = Clone(before);
        after.Circuit.Name = "Estación";
        var wire = after.Circuit.Connect(new PinRef("R1", "1"), new PinRef("R2", "1"));
        after.Mechanics.Parts[0] = after.Mechanics.Parts[0] with { Pose = new Mechanics.Pose(new Vector3(0.001f, 0, 0)) };
        Assert.Equal(
        [
            "Se añadió el cable R1.1 → R2.1",
            "Se forma la red de R1.1, R2.1",
            "Tapa se movió menos de 0,1 mm",
            "El montaje se llama ahora «Estación» (antes «»)",
        ], Diff(before, after).Select(c => c.Text));
        Assert.Contains("Se deshace la red de R1.1, R2.1", Diff(after, before).Select(c => c.Text));
        _ = wire;
    }

    [Fact]
    public void B4_and_B12_a_guide_step_is_not_in_every_view_and_is_lost_with_another_guide()
    {
        var anchor = new CommentAnchor(AnchorKind.GuideStep) { Target = @"C:\guias\led.json", Detail = "3" };
        Assert.False(anchor.ShownIn("montaje"));
        var assembly = new Assembly { GuidePath = @"C:\guias\led.json" };
        Assert.Equal("paso 3 de la guía", CommentAnchors.Describe(anchor, assembly));
        assembly.GuidePath = @"C:\guias\otra.json";
        Assert.Null(CommentAnchors.Describe(anchor, assembly));
    }

    [Fact]
    public void B5_restoring_a_whole_version_does_not_change_it()
    {
        var version = Station();
        string json = AssemblyJson.Write(version);
        var views = new CircuitViews(EstacionMeteoTests.Catalog, Clone(version));
        views.Assembly.GuidePath = @"C:\guias\otra.json";
        views.SetValue("NTC1", 1000);
        views.RestoreAll("restaurar", version);
        Assert.Equal(json, AssemblyJson.Write(version));
    }

    [Fact]
    public void A1_a_removed_operation_points_to_itself_for_restoring()
    {
        var before = Station();
        var after = Clone(before);
        after.Mechanics.PartDefinitions[0].Features.RemoveAt(1);
        var change = Assert.Single(Diff(before, after));
        Assert.Equal(("Caja: se quitó Chaflán 1", "F2"), (change.Text, change.Anchor?.Detail));
    }
}
