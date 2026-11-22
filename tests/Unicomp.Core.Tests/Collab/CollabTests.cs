using System.Text;
using Unicomp.Core.Cad;
using Unicomp.Core.Circuit;
using Unicomp.Core.Collab;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Collab;

/// <summary>Rondas E1 (comentarios) y E2 (historial, diferencias y restaurar) de diseno-equipo-animacion-plataformas.md §8.2 y §8.3.</summary>
public sealed class CollabTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "unicomp-e1-" + Guid.NewGuid().ToString("N"));
    private static readonly TeamIdentity Ana = TeamIdentity.From("Ana", null, null)!;
    private static readonly TeamIdentity Luis = TeamIdentity.From("Luis Pérez", null, null)!;
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 10, 0, 0, TimeSpan.FromHours(-5));
    private const string Sketch = "codigo/U3/estacion/estacion.ino";

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Project()
    {
        string folder = Path.Combine(_root, "estacion" + UnicompFolder.Extension);
        UnicompFolder.Save(folder, Station(), null);
        return folder;
    }

    /// <summary>La estación de Sensores (EstacionMeteoTests) colocada en el 3D, con una pieza del CAD con su redondeo.</summary>
    private static Assembly Station()
    {
        var assembly = new Assembly { Circuit = EstacionMeteoTests.Estacion() };
        AutoPlace3D.Fill(assembly.Circuit, assembly.Layout3D, EstacionMeteoTests.Catalog);
        assembly.Circuit.EnsureUids();
        string id = assembly.Mechanics.AddModeledPart("Caja", null, 3);
        assembly.Mechanics.FindDefinition(id)!.Features.Add(new Feature("F1", "Fillet") { Name = "Redondeo 1", Params = new Dictionary<string, string> { ["radius"] = "2" } });
        return assembly;
    }

    private static Assembly Clone(Assembly a) => AssemblyJson.Read(AssemblyJson.Write(a));

    private static Dictionary<string, byte[]> Code(string text) => new() { [Sketch] = Encoding.UTF8.GetBytes(text) };

    // ---- E1: comentarios ----

    [Fact]
    public void Comment_on_a_pin_shows_in_assembly_and_schematic_and_survives_deleting_the_part()
    {
        var views = new CircuitViews(EstacionMeteoTests.Catalog, Station());
        var (anchor, label) = CommentAnchors.ForSelection(views.Assembly, "NTC1", new PinRef("NTC1", "1"));
        Assert.Equal(AnchorKind.Pin, anchor.Kind);
        Assert.Equal("NTC1.1", label);
        Assert.True(anchor.ShownIn("montaje"));
        Assert.True(anchor.ShownIn("esquema"));
        Assert.False(anchor.ShownIn("mecanica"));

        string folder = Project();
        string thread = ProjectComments.Change(folder, f => f.Add(anchor, label, "Este pin no aguanta 5 V", Ana, Now, "montaje").Id);
        // Renombrar no pierde el ancla (va por Uid) y la etiqueta se pone al día.
        Assert.True(views.SetReference("NTC1", "NTC7"));
        var file = ProjectComments.Load(folder);
        Assert.Empty(CommentAnchors.Refresh(file, views.Assembly, null, out bool changed));
        Assert.True(changed);
        Assert.Equal("NTC7.1", file.Thread(thread).Label);

        views.RemoveComponent("NTC7");
        var lost = CommentAnchors.Refresh(file, views.Assembly, null, out changed);
        Assert.False(changed);
        Assert.Equal(thread, Assert.Single(lost).Id);
        Assert.Equal("NTC7.1", lost[0].Label);
        Assert.Equal("Este pin no aguanta 5 V", lost[0].Messages[0].Text);
    }

    [Fact]
    public void Threads_reply_resolve_reopen_and_mentions_round_trip_through_the_folder()
    {
        string folder = Project();
        string id = ProjectComments.Change(folder, f => f.Add(CommentAnchor.Project, "Proyecto", "Falta el informe", Ana, Now).Id);
        ProjectComments.Change(folder, f => f.Reply(id, "Lo hago yo, @Ana; ¿y la caja, @Luis Pérez?", Luis, Now.AddMinutes(5)));
        var file = ProjectComments.Load(folder);
        Assert.Equal(["Ana", "Luis Pérez"], file.Members());
        Assert.Single(file.Mentioning("Ana"));
        Assert.Empty(file.Mentioning("Luis Pérez")); // su propio mensaje no le menciona
        Assert.Empty(file.Mentioning("An"));

        ProjectComments.Change(folder, f => { f.SetResolved(id, true, Ana, Now.AddHours(1)); return 0; });
        file = ProjectComments.Load(folder);
        Assert.True(file.Thread(id).Resolved);
        Assert.Equal("Ana", file.Thread(id).ResolvedBy);
        Assert.Empty(file.Mentioning("Ana"));
        Assert.Equal(2, file.Thread(id).Messages.Count);
        Assert.Equal(Now.AddMinutes(5), file.Thread(id).Messages[1].Time);
        ProjectComments.Change(folder, f => { f.SetResolved(id, false, Ana, Now); return 0; });
        Assert.False(ProjectComments.Load(folder).Thread(id).Resolved);

        Assert.Throws<ArgumentException>(() => file.Reply(id, "   ", Ana, Now));
        Assert.Throws<KeyNotFoundException>(() => file.Reply("no", "hola", Ana, Now));
    }

    [Fact]
    public void Comments_and_history_live_in_the_folder_but_do_not_travel_in_the_zip_nor_get_deleted_on_save()
    {
        string folder = Project();
        ProjectComments.Change(folder, f => f.Add(CommentAnchor.Project, "Proyecto", "Hola", Ana, Now));
        using (var zip = new MemoryStream())
        {
            UnicompFolder.ToZip(folder, zip);
            ProjectHistory.Create(folder, zip.ToArray(), "Primera", "", Ana, Now);
        }
        UnicompFolder.Save(folder, Station(), null);
        Assert.True(File.Exists(Path.Combine(folder, "equipo", "comentarios.json")));
        Assert.True(File.Exists(Path.Combine(folder, ProjectHistory.Folder, "v0001.unicomp")));
        Assert.DoesNotContain(UnicompFolder.Read(folder), e => e.Key.StartsWith("equipo/", StringComparison.Ordinal) || e.Key.StartsWith(ProjectHistory.Folder, StringComparison.Ordinal));
        // JSON con LF y sangría de dos espacios, como el resto de la carpeta.
        string json = File.ReadAllText(Path.Combine(folder, "equipo", "comentarios.json"));
        Assert.DoesNotContain("\r", json, StringComparison.Ordinal);
        Assert.Contains("\n  \"threads\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Anchors_of_wires_parts_features_and_code_are_described_or_lost()
    {
        var a = Station();
        string definition = a.Mechanics.PartDefinitions[0].Id;
        string wire = a.Circuit.Wires[0].Id;
        Assert.StartsWith("cable ", CommentAnchors.Describe(new(AnchorKind.Wire) { Target = wire }, a), StringComparison.Ordinal);
        Assert.Equal("Caja", CommentAnchors.Describe(new(AnchorKind.MechPart) { Target = a.Mechanics.Parts[0].Id }, a));
        Assert.Equal("Caja › Redondeo 1", CommentAnchors.Describe(new(AnchorKind.Feature) { Target = definition, Detail = "F1" }, a));
        Assert.Null(CommentAnchors.Describe(new(AnchorKind.Feature) { Target = definition, Detail = "F9" }, a));
        Assert.Equal((AnchorKind.Feature, "F1"), (CommentAnchors.ForSelection(a, "NTC1", feature: (definition, "F1")).Anchor.Kind, CommentAnchors.ForSelection(a, null, feature: (definition, "F1")).Anchor.Detail));
        Assert.Equal(AnchorKind.Project, CommentAnchors.ForSelection(a, "NO_EXISTE").Anchor.Kind);

        // El ancla de código se reubica por su texto al editar alrededor y se pierde si el texto desaparece.
        var code = new CommentAnchor(AnchorKind.Code) { Target = Sketch, Detail = "2", Context = "delay(1000);" };
        Assert.Equal("estacion.ino, línea 2", CommentAnchors.Describe(code, a, Code("void loop() {\n  delay(1000);\n}\n")));
        Assert.Equal("estacion.ino, línea 4", CommentAnchors.Describe(code, a, Code("// a\n// b\nvoid loop() {\n  delay(1000);\n}\n")));
        Assert.Null(CommentAnchors.Describe(code, a, Code("void loop() {\n  delay(500);\n}\n")));
    }

    // ---- E2: historial, diferencias y restaurar ----

    /// <summary>Terminado cuando de E2: entre dos versiones de la estación, el comparador lista exactamente los 7 cambios sembrados.</summary>
    [Fact]
    public void Diff_between_two_versions_of_the_station_lists_exactly_the_seven_seeded_changes()
    {
        var before = Station();
        var after = Clone(before);
        var views = new CircuitViews(EstacionMeteoTests.Catalog, after);
        // 1. Renombrar NTC1 (como lo hace la app, con los cables y las vistas).
        Assert.True(views.SetReference("NTC1", "NTC2"));
        after = views.Assembly;
        // 2. Otro valor para una resistencia.
        int r = after.Circuit.Components.FindIndex(c => c.DefinitionId == "Resistencia_10k");
        string resistor = after.Circuit.Components[r].Reference;
        string was = Unicomp.Core.Editor.UnitValue.Format(after.Circuit.Components[r].Value!.Value);
        after.Circuit.Components[r] = after.Circuit.Components[r] with { Value = 4700 };
        // 3. Una pieza nueva.
        after.Circuit.Components.Add(new ComponentInstance("R99", "Resistencia_10k", 1000) { Uid = ComponentUid.New() });
        // 4. Mover U1 10 mm en el 3D.
        int u1 = after.Layout3D.Placements.FindIndex(p => p.Reference == "U1");
        after.Layout3D.Placements[u1] = after.Layout3D.Placements[u1] with { Position = after.Layout3D.Placements[u1].Position + new Vector3(0.01f, 0, 0) };
        // 5. Otra ruta para un cable del 3D.
        Assert.NotEmpty(after.Layout3D.Wires);
        after.Layout3D.Wires[0] = after.Layout3D.Wires[0] with { Points = [new Vector3(0, 0.02f, 0)] };
        // 6. Redondeo 1: 2 → 3 mm.
        var definition = after.Mechanics.PartDefinitions[0];
        definition.Features[0] = definition.Features[0] with { Params = new Dictionary<string, string> { ["radius"] = "3" } };
        // 7. El programa del ESP32 (una línea cambiada, una añadida).

        var changes = ProjectDiff.Compare(
            new ProjectSnapshot(before, Code("void setup() {}\nvoid loop() {\n  delay(1000);\n}\n")),
            new ProjectSnapshot(after, Code("void setup() {}\nvoid loop() {\n  delay(500);\n  leer();\n}\n")));

        string[] expected =
        [
            "Circuito · Changed · NTC1 se llama ahora NTC2",
            $"Circuito · Changed · {resistor}: valor {was} → 4,7k",
            "Circuito · Added · Se añadió R99 (1k)",
            "3D · Changed · U1 se movió 10 mm",
            $"3D · Changed · El cable {after.Layout3D.Wires[0].Id} va por otra ruta",
            "CAD · Changed · Caja › Redondeo 1: radius 2 → 3",
            "Código · Changed · U3/estacion/estacion.ino: +2 −1 líneas",
        ];
        Assert.Equal(expected.Order(StringComparer.Ordinal), changes.Select(c => $"{c.Section} · {c.Kind} · {c.Text}").Order(StringComparer.Ordinal));
        Assert.Empty(ProjectDiff.Compare(new ProjectSnapshot(before, Code("x")), new ProjectSnapshot(Clone(before), Code("x"))));
        // Cada cambio de objeto lleva su ancla para «Ir» y «Restaurar».
        Assert.All(changes, c => Assert.NotNull(c.Anchor));
    }

    [Fact]
    public void Diff_recomputes_nets_and_reports_joins_and_splits()
    {
        var before = new Assembly();
        foreach (var r in new[] { "R1", "R2", "R3", "R4" }) before.Circuit.Components.Add(new ComponentInstance(r, "Resistencia_10k"));
        before.Circuit.EnsureUids();
        before.Circuit.Connect(new PinRef("R1", "1"), new PinRef("R2", "1"));
        var middle = before.Circuit.Connect(new PinRef("R2", "1"), new PinRef("R3", "1"));
        before.Circuit.Connect(new PinRef("R3", "1"), new PinRef("R4", "1"));
        var after = Clone(before);
        after.Circuit.Wires.RemoveAll(w => w.Id == middle.Id);
        var none = new Dictionary<string, byte[]>();
        var split = ProjectDiff.Compare(new ProjectSnapshot(before, none), new ProjectSnapshot(after, none)).Select(c => c.Text).ToList();
        Assert.Equal(["Se quitó el cable R2.1 → R3.1", "Se separan las redes de R1.1 y R3.1"], split);
        var join = ProjectDiff.Compare(new ProjectSnapshot(after, none), new ProjectSnapshot(before, none)).Select(c => c.Text).ToList();
        Assert.Equal(["Se añadió el cable R2.1 → R3.1", "Se unen las redes de R1.1 y R3.1"], join);
    }

    [Fact]
    public void Renaming_a_part_is_one_change_even_with_pin_wires_and_measurements()
    {
        var start = Station();
        var pin = new Unicomp.Core.Nets.Terminal(new PinRef("NTC1", "1"), null);
        start.Layout3D.Wires.Add(new LayoutWire("LX", pin, new Unicomp.Core.Nets.Terminal(new PinRef("U1", "1"), null)));
        start.Measurements.Add(new NotedMeasurement(pin, new Unicomp.Core.Nets.Terminal(new PinRef("U1", "1"), null), new Unicomp.Core.Editor.Measurement(1.0, null, null)));
        start.Mechanics.Bodies.Add(new Unicomp.Core.Mechanics.MechBody("NTC1"));
        // Una edición cualquiera deja el montaje reconciliado (el cable del 3D ya tiene su cable lógico).
        var settled = new CircuitViews(EstacionMeteoTests.Catalog, start);
        settled.SetNotes("U1", "probado");
        var before = Clone(settled.Assembly);
        var views = new CircuitViews(EstacionMeteoTests.Catalog, Clone(before));
        Assert.True(views.SetReference("NTC1", "NTC2"));
        var changes = ProjectDiff.Compare(new ProjectSnapshot(before, new Dictionary<string, byte[]>()), new ProjectSnapshot(views.Assembly, new Dictionary<string, byte[]>()));
        Assert.Equal("NTC1 se llama ahora NTC2", Assert.Single(changes).Text);
        // Guardar el código con otros saltos de línea no es un cambio.
        Assert.Empty(ProjectDiff.Compare(new ProjectSnapshot(before, Code("a\nb\n")), new ProjectSnapshot(before, Code("a\r\nb"))));
    }

    [Fact]
    public void Reordering_cad_operations_is_listed()
    {
        var before = Station();
        before.Mechanics.PartDefinitions[0].Features.Add(new Feature("F2", "Chamfer") { Name = "Chaflán 1" });
        var after = Clone(before);
        after.Mechanics.PartDefinitions[0].Features.Reverse();
        var changes = ProjectDiff.Compare(new ProjectSnapshot(before, new Dictionary<string, byte[]>()), new ProjectSnapshot(after, new Dictionary<string, byte[]>()));
        Assert.Equal("Caja: cambia el orden de las operaciones", Assert.Single(changes).Text);
    }

    [Fact]
    public void A_broken_comment_file_or_a_lost_index_does_not_block_the_project()
    {
        string folder = Project();
        Directory.CreateDirectory(Path.Combine(folder, "equipo"));
        File.WriteAllText(Path.Combine(folder, "equipo", "comentarios.json"), "{\"threads\":[{\"id\":\"a\",\"anchor\":{\"kind\":\"Project\"},\"messages\":[]}]}");
        Assert.Throws<InvalidDataException>(() => ProjectComments.Load(folder));

        // Si versiones.json se pierde, la versión nueva no pisa el archivo que quedó.
        ProjectHistory.Create(folder, [1, 2, 3], "Una", "", Ana, Now);
        File.Delete(Path.Combine(folder, ProjectHistory.Folder, "versiones.json"));
        Assert.Equal(2, ProjectHistory.Create(folder, [4, 5], "Otra", "", Ana, Now).Number);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(folder, ProjectHistory.Folder, "v0001.unicomp")));
        Assert.Contains(".unicomp-historial/", File.ReadAllText(Path.Combine(folder, ".gitignore")), StringComparison.Ordinal);
    }

    [Fact]
    public void Line_diff_keeps_order_and_counts()
    {
        var lines = ProjectDiff.Lines("a\nb\nc\nd\n", "a\nx\nc\nd\ne\n");
        Assert.Equal(" a|-b|+x| c| d|+e", string.Join("|", lines.Select(l => l.Kind + l.Text)));
        Assert.Equal("+a", string.Join("|", ProjectDiff.Lines("", "a").Select(l => l.Kind + l.Text)));
    }

    [Fact]
    public void Versions_are_numbered_signed_and_never_overwritten()
    {
        string folder = Project();
        byte[] zip1, zip2;
        using (var m = new MemoryStream()) { UnicompFolder.ToZip(folder, m); zip1 = m.ToArray(); }
        var v1 = ProjectHistory.Create(folder, zip1, "Antes de cambiar a ESP32-S3", "con la caja de MDF", Ana, Now);
        var changed = Station();
        changed.Circuit.Components[0] = changed.Circuit.Components[0] with { Notes = "probado" };
        UnicompFolder.Save(folder, changed, null);
        using (var m = new MemoryStream()) { UnicompFolder.ToZip(folder, m); zip2 = m.ToArray(); }
        var v2 = ProjectHistory.Create(folder, zip2, "Probado", "", Luis, Now.AddHours(1), ProjectHistory.Auto);

        Assert.Equal((1, "Ana", 2, "Luis Pérez", "auto"), (v1.Number, v1.Author, v2.Number, v2.Author, v2.Kind));
        Assert.Equal(2, ProjectHistory.List(folder).Count);
        Assert.Equal(zip1, ProjectHistory.Read(folder, 1));
        var diff = ProjectDiff.Compare(ProjectSnapshot.FromZip(ProjectHistory.Read(folder, 1)), ProjectSnapshot.FromZip(ProjectHistory.Read(folder, 2)));
        Assert.Equal($"{changed.Circuit.Components[0].Reference}: cambia notes", Assert.Single(diff).Text);
        Assert.Throws<ArgumentException>(() => ProjectHistory.Create(folder, zip1, " ", "", Ana, Now));
        Assert.Throws<KeyNotFoundException>(() => ProjectHistory.Read(folder, 9));
    }

    [Fact]
    public void Restore_a_component_a_cad_part_or_the_whole_version_is_one_undo_step()
    {
        var old = Station();
        var views = new CircuitViews(EstacionMeteoTests.Catalog, Clone(old));
        string uid = views.Circuit.Component("NTC1").Uid;
        Assert.True(views.SetReference("NTC1", "NTC5"));
        views.SetValue("NTC5", 1000);
        views.RemoveComponent("LDR1");
        views.EditMechanics("radio", m => m.PartDefinitions[0].Features[0] = m.PartDefinitions[0].Features[0] with { Params = new Dictionary<string, string> { ["radius"] = "5" } });

        views.RestoreComponent(old, uid);
        Assert.Equal(old.Circuit.ByUid(uid), views.Circuit.ByUid(uid));
        Assert.Equal("devolver NTC1 como estaba", views.History.UndoLabel);
        views.Undo();
        Assert.Equal("NTC5", views.Circuit.ByUid(uid)!.Reference);
        views.Redo();

        // Una pieza borrada vuelve con sus cables a lo que sigue en el montaje.
        string ldr = old.Circuit.Component("LDR1").Uid;
        views.RestoreComponent(old, ldr);
        Assert.Equal("LDR1", views.Circuit.ByUid(ldr)!.Reference);
        Assert.Equal(old.Circuit.Wires.Count(w => w.A.Component == "LDR1" || w.B.Component == "LDR1"), views.Circuit.Wires.Count(w => w.A.Component == "LDR1" || w.B.Component == "LDR1"));
        Assert.NotNull(views.Layout.PlacementOf("LDR1"));

        views.RestoreMechanics(old, old.Mechanics.PartDefinitions[0].Id);
        Assert.Equal("2", views.Assembly.Mechanics.PartDefinitions[0].Features[0].Params["radius"]);

        views.SetValue("NTC1", 2000);
        views.RestoreAll("restaurar la versión 1", Clone(old));
        Assert.Empty(ProjectDiff.Compare(new ProjectSnapshot(old, new Dictionary<string, byte[]>()), new ProjectSnapshot(views.Assembly, new Dictionary<string, byte[]>())));
        views.Undo();
        Assert.Equal(2000, views.Circuit.Component("NTC1").Value);

        // Otra pieza con la referencia de la versión: no se pisa.
        var clash = new CircuitViews(EstacionMeteoTests.Catalog, Clone(old));
        Assert.True(clash.SetReference("NTC1", "NTC9"));
        Assert.True(clash.SetReference("LDR1", "NTC1"));
        Assert.Throws<InvalidOperationException>(() => clash.RestoreComponent(old, uid));
    }
}
