// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Circuit;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Segunda revisión de Devin sobre E1 y E2 (22-nov, N1–N14): cada prueba se vio fallar con el código de antes del arreglo.</summary>
public sealed class CollabReviewTests2 : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1r2-" + Guid.NewGuid().ToString("N"));
    private static readonly TeamIdentity Ana = TeamIdentity.From("Ana", null, null)!;
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 10, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, byte[]> NoCode = [];

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Project(Assembly? assembly = null)
    {
        string folder = Path.Combine(_root, Guid.NewGuid().ToString("N")[..8] + UnicompFolder.Extension);
        UnicompFolder.Save(folder, assembly ?? new Assembly(), null);
        return folder;
    }

    private static Assembly Station()
    {
        var assembly = new Assembly { Circuit = EstacionMeteoTests.Estacion() };
        AutoPlace3D.Fill(assembly.Circuit, assembly.Layout3D, EstacionMeteoTests.Catalog);
        assembly.Circuit.EnsureUids();
        return assembly;
    }

    private static Assembly Clone(Assembly a) => AssemblyJson.Read(AssemblyJson.Write(a));

    [Fact]
    public void N1_a_comment_on_the_step_of_the_open_guide_is_anchored_before_saving_and_after_undo()
    {
        var session = new EditorSession(EstacionMeteoTests.Catalog);
        session.OpenGuide(new Guide { Title = "LED" }, @"C:\guias\led.json");
        var anchor = new CommentAnchor(AnchorKind.GuideStep) { Target = @"C:\guias\led.json", Detail = "1" };
        Assert.NotNull(CommentAnchors.Describe(anchor, session.Views.Assembly));
        session.Views.SetName("otro");
        session.Views.Undo();
        Assert.NotNull(CommentAnchors.Describe(anchor, session.Views.Assembly));
    }

    [Fact]
    public async Task N2_two_writers_at_once_lose_no_comment_nor_version()
    {
        string folder = Project();
        async Task Comments(string who) => await Task.Run(() =>
        {
            for (int i = 0; i < 25; i++) ProjectComments.Change(folder, f => f.Add(CommentAnchor.Project, "Proyecto", $"{who} {i}", Ana, Now));
        });
        await Task.WhenAll(Comments("a"), Comments("b"));
        Assert.Equal(50, ProjectComments.Load(folder).Threads.Count);

        async Task Versions() => await Task.Run(() =>
        {
            for (int i = 0; i < 10; i++) ProjectHistory.Create(folder, [(byte)i], "v", "", Ana, Now);
        });
        await Task.WhenAll(Versions(), Versions());
        var list = ProjectHistory.List(folder);
        Assert.Equal(20, list.Count);
        Assert.Equal(20, list.Select(v => v.Number).Distinct().Count());
        Assert.Equal(20, Directory.EnumerateFiles(Path.Combine(folder, ProjectHistory.Folder), "v*.unicomp").Count());
    }

    [Fact]
    public void N3_saving_completes_the_gitignore_of_an_older_project_and_keeps_the_lock_out_of_git()
    {
        string folder = Project();
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "mis-notas/\n.unicomp-cache/\n");
        UnicompFolder.Save(folder, new Assembly(), null);
        var lines = File.ReadAllLines(Path.Combine(folder, ".gitignore"));
        Assert.Contains("mis-notas/", lines);
        Assert.Contains(".unicomp-historial/", lines);
        Assert.Contains("equipo/abierto-por.json", lines);
        Assert.Single(lines, l => l == ".unicomp-cache/");
    }

    [Fact]
    public void N4_a_lock_that_cannot_be_written_fails_at_once()
    {
        string folder = Project();
        Directory.CreateDirectory(Path.Combine(folder, "equipo", "abierto-por.json"));
        var clock = Stopwatch.StartNew();
        Assert.ThrowsAny<IOException>(() => ProjectLock.Acquire(folder, Ana, "a", Now));
        Assert.True(clock.ElapsedMilliseconds < 250, $"tardó {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void N5_and_N14_a_heartbeat_does_not_bring_back_a_deleted_lock_as_nobody()
    {
        string folder = Project();
        Assert.Null(ProjectLock.Acquire(folder, Ana, "a", Now));
        File.Delete(Path.Combine(folder, "equipo", "abierto-por.json"));
        Assert.False(ProjectLock.Heartbeat(folder, "a", Now.AddSeconds(30)));
        Assert.Null(ProjectLock.Read(folder));
    }

    [Fact]
    public void N6_wires_are_colored_when_comparing()
    {
        var marks = ProjectDiff.Marks([new ProjectChange(ProjectDiff.CircuitSection, ChangeKind.Added, "cable", new CommentAnchor(AnchorKind.Wire) { Target = "w7" })]);
        Assert.Equal(ChangeKind.Added, marks["w7"]);
    }

    [Fact]
    public void N7_mechanical_parts_and_cad_operations_get_a_pin()
    {
        var a = new Assembly();
        a.Mechanics.Parts.Add(new MechPart("M1", "Tapa", PartKind.Commercial));
        string definition = a.Mechanics.AddModeledPart("Caja", null, 3);
        var file = new CommentFile();
        file.Add(new CommentAnchor(AnchorKind.MechPart) { Target = "M1" }, "Tapa", "uno", Ana, Now);
        file.Add(new CommentAnchor(AnchorKind.Feature) { Target = definition }, "Caja", "dos", Ana, Now);
        Assert.Equal(2, CommentAnchors.Pins(file, a).Count);
    }

    [Fact]
    public void N10_saving_the_project_survives_a_leftover_temporary_file_held_open()
    {
        string folder = Project();
        using var held = new FileStream(Path.Combine(folder, "circuito.json.unicomp-tmp"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        var assembly = new Assembly();
        assembly.Circuit.Name = "otro";
        UnicompFolder.Save(folder, assembly, null);
        Assert.Equal("otro", UnicompFolder.Load(folder).Circuit.Name);
    }

    [Fact]
    public void N11_a_restored_wire_to_a_hole_that_no_longer_exists_is_left_out()
    {
        var version = Station();
        var pin = new Terminal(new PinRef("NTC1", "1"), null);
        version.Layout3D.Wires.Add(new LayoutWire("cx", pin, Terminal.Of(new Hole("a", 999))));
        var views = new CircuitViews(EstacionMeteoTests.Catalog, Clone(version));
        views.RemoveComponent("NTC1");
        views.RestoreComponent(version, version.Circuit.Component("NTC1").Uid);
        Assert.DoesNotContain(views.Layout.Wires, w => w.B.Hole is { Column: 999 });
    }

    [Fact]
    public void N12_the_html_annex_keeps_the_lines_of_a_conversation()
    {
        var model = new Report.ReportModel { Title = "t", Sections = Report.ReportSections.Comments, Comments = new Report.ReportTable(["a", "b", "c"], [["x", "Ana: uno\nLuis: dos", "z"]]) };
        Assert.Contains("Ana: uno<br>Luis: dos", Report.ReportWriter.ToHtml(model), StringComparison.Ordinal);
    }

    [Fact]
    public void B12_an_imported_mesh_that_changes_under_the_same_name_is_listed()
    {
        var before = new Assembly();
        before.Mechanics.Parts.Add(new MechPart("P1", "Soporte", PartKind.Imported) { MeshFile = "mecanica/P1.stl" });
        before.Mechanics.Meshes["mecanica/P1.stl"] = new PartMesh([0, 0, 0, 1, 0, 0, 0, 1, 0], [0, 1, 2]);
        var after = Clone(before);
        after.Mechanics.Meshes["mecanica/P1.stl"] = new PartMesh([0, 0, 0, 2, 0, 0, 0, 1, 0], [0, 1, 2]);
        var changes = ProjectDiff.Compare(new ProjectSnapshot(before, NoCode), new ProjectSnapshot(after, NoCode));
        Assert.Equal("Soporte: cambia su malla", Assert.Single(changes).Text);
    }

    [Fact]
    public void N8_a_logical_wire_without_a_3d_route_can_be_chosen_in_the_schematic()
    {
        var session = new EditorSession(EstacionMeteoTests.Catalog, Station());
        string wire = session.Views.Circuit.Wires[0].Id;
        session.Schematic.SelectWire(wire);
        Assert.Equal(wire, session.Schematic.SelectedWire);
        session.Schematic.SelectWire("no-existe");
        Assert.Null(session.Schematic.SelectedWire);
    }
}
