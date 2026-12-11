// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests.Cad;

/// <summary>C2.2: regeneración incremental por huella, caché en memoria y en el .unicomp, y regeneración en segundo plano.</summary>
public sealed class PartRegenerationTests
{
    /// <summary>Una placa y 38 operaciones más: 12 agujeros, cada uno con su plano de referencia y su boceto, y dos planos al final.</summary>
    private static PartBuilder Forty()
    {
        var b = new PartBuilder();
        string s = b.Sketch(d => d.Rect(0, 0, 300, 40));
        b.Extrude(s, 5);
        for (int i = 0; i < 12; i++)
        {
            string plane = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", (i % 3).ToString(CultureInfo.InvariantCulture)));
            b.Refs(plane, "plane", TopoRef.Origin("xy"));
            double x = 10 + 22 * i;
            string h = b.Sketch(d => d.Circle(x, 20, 3));
            b.Extrude(h, 5, ("op", "cut"));
        }
        for (int i = 0; i < 2; i++) b.Refs(b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "30")), "plane", TopoRef.Origin("xy"));
        Assert.Equal(40, b.Part.Features.Count);
        return b;
    }

    [OcctFact]
    public void Changing_operation_10_of_40_rebuilds_the_30_from_it()
    {
        var b = Forty();
        var first = b.Ok();
        Assert.Equal(40, first.Rebuilt);
        Assert.Equal(0, b.Ok().Rebuilt);
        // La operación de índice 10 (el corte del cuarto agujero): las 10 de antes salen de la caché; ella y las 29 de después, no.
        string tenth = b.Part.Features[10].Id;
        Assert.Equal(FeatureKinds.Extrude, b[tenth].Kind);
        b.Set(tenth, "distance", "6");
        var changed = b.Ok();
        Assert.Equal(30, changed.Rebuilt);
        Assert.Equal(PartBuilder.Volume(first), PartBuilder.Volume(changed), 6);
        // Deshacer el cambio: todas las huellas vuelven a estar.
        b.Set(tenth, "distance", "5");
        Assert.Equal(0, b.Ok().Rebuilt);
    }

    [OcctFact]
    public void Renaming_or_annotating_does_not_regenerate()
    {
        var b = Forty();
        b.Ok();
        string id = b.Part.Features[5].Id;
        b[id] = b[id] with { Name = "Otro nombre", Note = "nota", Folder = "Agujeros" };
        Assert.Equal(0, b.Ok().Rebuilt);
    }

    [OcctFact]
    public void Background_regeneration_matches_and_a_newer_request_cancels_the_older()
    {
        var b = Forty();
        var service = new PartService(Kernel.Occt, b.Cache);
        // Una consulta tiene el candado de la pieza: la primera regeneración espera y la segunda la cancela mientras espera.
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var query = Task.Run(() => service.Use(b.Part.Id, _ => { held.Set(); release.Wait(); return 0; }));
        held.Wait();
        var slow = service.RegenerateAsync(b.Part, b.Context);
        var fast = service.RegenerateAsync(b.Part, b.Context);
        Assert.Throws<OperationCanceledException>(() => slow.GetAwaiter().GetResult());
        release.Set();
        query.GetAwaiter().GetResult();
        var done = fast.GetAwaiter().GetResult();
        Assert.Equal(PartBuilder.Volume(b.Ok()), PartBuilder.Volume(done), 6);
        // La copia se regenera aunque la pieza cambie mientras tanto.
        var task = service.RegenerateAsync(b.Part, b.Context);
        b.Part.Features.Clear();
        Assert.NotNull(task.GetAwaiter().GetResult().Body);
    }

    [OcctFact]
    public void Opening_draws_from_the_cache_in_the_file_without_regenerating()
    {
        var b = Forty();
        var r = b.Ok();
        var mesh = Kernel.Occt.Mesh(r.Body!.Shape);
        var entries = PartCache.Export(Kernel.Occt, r.BodyHash, r.Body, mesh);
        var a = new Assembly();
        a.Mechanics.PartDefinitions.Add(b.Part);
        using var file = new MemoryStream();
        UnicompFile.Save(file, a, null, entries);
        file.Position = 0;
        var loaded = UnicompFile.Load(file);
        file.Position = 0;
        var cache = new PartCache();
        cache.Import(UnicompFile.ReadEntries(file, PartCache.Folder));
        var part = loaded.Mechanics.PartDefinitions.Single();

        // Dibujar: la malla del archivo, sin kernel ni regenerar.
        var (final, hash, _) = PartRegenerator.Hashes(part, b.Context, Kernel.Occt.Version);
        Assert.Equal(r.FinalHash, final);
        Assert.Equal(r.BodyHash, hash);
        var stored = cache.StoredMesh(hash)!;
        Assert.Equal(mesh.TriangleCount, stored.TriangleCount);
        Assert.Equal(mesh.Positions, stored.Positions);

        // Regenerar: el cuerpo sale del archivo; solo se hacen los dos planos del final (el archivo no guarda geometría de referencia).
        var again = new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context);
        Assert.Equal(2, again.Rebuilt);
        Assert.All(again.Features, f => Assert.Equal(FeatureStatus.Ok, f.Status));
        Assert.Equal(0, new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context).Rebuilt);
        Assert.Equal(PartBuilder.Volume(r), PartBuilder.Volume(again), 6);
        Assert.Equal(r.Body.Names, again.Body!.Names);
        // Y si se edita la última operación, se recalcula desde el principio (el archivo solo trae la forma final).
        part.Features[^1] = part.Features[^1].With("distance", "4");
        Assert.True(new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context).Rebuilt > 0);
    }

    [OcctFact]
    public void A_damaged_cache_entry_is_ignored()
    {
        var b = Forty();
        var r = b.Ok();
        var cache = new PartCache();
        cache.Import(new Dictionary<string, byte[]>
        {
            [PartCache.Folder + r.FinalHash + ".brep"] = "esto no es un brep"u8.ToArray(),
            [PartCache.Folder + r.FinalHash + ".names"] = "a\tb"u8.ToArray(),
            [PartCache.Folder + r.FinalHash + ".mesh"] = [1, 2, 3],
        });
        Assert.Null(cache.StoredMesh(r.FinalHash));
        var again = new PartRegenerator(Kernel.Occt, cache).Regenerate(b.Part, b.Context);
        Assert.Equal(40, again.Rebuilt);
    }

    [OcctFact]
    public void Session_saves_the_cache_and_the_reopened_session_uses_it()
    {
        var session = new Unicomp.Core.Editor.EditorSession(TestCatalog.Create());
        string id = session.Part.NewPart("Placa");
        session.Sketch.NewSketch();
        session.Sketch.SetTool(SketchTool.Rectangle);
        session.Sketch.Click(0, 0);
        session.Sketch.Click(50, 30);
        string sk = session.Part.Definition!.Features[0].Id;
        session.Part.Add(new Feature("", FeatureKinds.Extrude).With("sketch", sk).With("distance", "6"));
        var r = session.Part.Regenerate();
        Assert.Equal(50 * 30 * 6, PartBuilder.Volume(r), 3);
        using var file = new MemoryStream();
        session.Save(file, null);
        file.Position = 0;
        var reopened = new Unicomp.Core.Editor.EditorSession(TestCatalog.Create());
        reopened.Load(file);
        var part = reopened.Views.Assembly.Mechanics.FindDefinition(id)!;
        Assert.NotNull(reopened.Part.StoredMesh(part));
        reopened.Part.Activate(id);
        Assert.Equal(0, reopened.Part.Regenerate().Rebuilt);
    }

    [Fact]
    public void Kernel_missing_turns_into_a_clear_message()
    {
        const string Reason = "unicomp_occt.dll no está: corra build\\compilar-occt.ps1.";
        var service = new PartService(() => (null, Reason));
        Assert.Null(service.Kernel);
        Assert.Equal(Reason, service.KernelMissing);
        var e = Assert.Throws<KernelException>(() => service.Regenerate(new PartDefinition(), new PartContext([])));
        Assert.Equal(Reason, e.Message);
        Assert.False(service.TryUse("PD1", _ => 0, out _));
    }

    /// <summary>Guarda y reabre: la regeneración tras abrir no puede quedarse con el resultado incompleto del archivo.</summary>
    private static (PartDefinition Part, PartCache Cache, PartResult Before) SaveAndReopen(PartBuilder b)
    {
        var r = b.Ok();
        var notes = r.Features.Last(f => f.Hash == r.BodyHash && f.Status == FeatureStatus.Ok).Notes;
        var entries = PartCache.Export(Kernel.Occt, r.BodyHash, r.Body!, Kernel.Occt.Mesh(r.Body!.Shape), notes);
        var a = new Assembly();
        a.Mechanics.PartDefinitions.Add(b.Part);
        using var file = new MemoryStream();
        UnicompFile.Save(file, a, null, entries);
        file.Position = 0;
        var part = UnicompFile.Load(file).Mechanics.PartDefinitions.Single();
        file.Position = 0;
        var cache = new PartCache();
        cache.Import(UnicompFile.ReadEntries(file, PartCache.Folder));
        return (part, cache, r);
    }

    [OcctFact]
    public void Reopened_with_a_sketch_last_then_extruding_it_is_ok()
    {
        var b = new PartBuilder();
        b.Extrude(b.Sketch(d => d.Rect(0, 0, 50, 30)), 6);
        string circle = b.Sketch(d => d.Circle(25, 15, 4));
        var (part, cache, before) = SaveAndReopen(b);
        var opened = new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context);
        Assert.Equal(1, opened.Rebuilt);
        Assert.NotNull(opened.Of(circle)!.Sketch);
        part.Features.Add(new Feature("F9", FeatureKinds.Extrude) { Name = "Corte" }.With("sketch", circle).With("distance", "6").With("op", "cut"));
        for (int i = 0; i < 2; i++)
        {
            var r = new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context);
            Assert.All(r.Features, f => Assert.True(f.Status == FeatureStatus.Ok, $"{f.FeatureId}: {f.Message}"));
            Assert.Equal(PartBuilder.Volume(before) - Math.PI * 16 * 6, PartBuilder.Volume(r), 2);
        }
    }

    [OcctFact]
    public void Reopened_with_a_plane_last_a_sketch_on_it_works_and_a_pattern_of_the_last_cut_has_its_tool()
    {
        var b = new PartBuilder();
        b.Extrude(b.Sketch(d => d.Rect(0, 0, 100, 30)), 6);
        string cut = b.Extrude(b.Sketch(d => d.Circle(10, 15, 3)), 6, ("op", "cut"));
        string plane = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "6"));
        b.Refs(plane, "plane", TopoRef.Origin("xy"));
        var (part, cache, before) = SaveAndReopen(b);
        Assert.Equal(1, new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context).Rebuilt);
        // Un boceto en el plano del final y su extrusión.
        var sketch = new Sketch { Id = "S9", Name = "Boceto 9" };
        new SketchDraw(sketch).Rect(80, 5, 10, 10);
        part.Features.Add(new Feature("F20", FeatureKinds.Sketch) { Name = "Boceto 9", Sketch = sketch }.WithRefs("plane", TopoRef.OfFeature(plane, "plane")));
        part.Features.Add(new Feature("F21", FeatureKinds.Extrude) { Name = "Saliente" }.With("sketch", "F20").With("distance", "4"));
        // Y un patrón del corte que venía en el archivo: necesita su herramienta, que el archivo no guarda.
        part.Features.Add(new Feature("F22", FeatureKinds.LinearPattern) { Name = "Patrón" }.With("features", cut).With("count", "3").With("spacing", "20").WithRefs("direction", TopoRef.Origin("x")));
        var r = new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context);
        Assert.All(r.Features, f => Assert.True(f.Status == FeatureStatus.Ok, $"{f.FeatureId}: {f.Message}"));
        Assert.Equal(PartBuilder.Volume(before) + 10 * 10 * 4 - 2 * Math.PI * 9 * 6, PartBuilder.Volume(r), 2);
    }

    [OcctFact]
    public void The_note_of_the_last_hole_survives_reopening()
    {
        var b = new PartBuilder();
        string box = b.Extrude(b.Sketch(d => d.Rect(0, 0, 40, 30)), 5);
        string points = b.Sketch(d => d.Point(20, 15), new TopoRef { Feature = box, Role = "cap-end" });
        string h = b.Add(FeatureKinds.Hole, ("sketch", points), ("size", "M3"), ("type", "countersink"), ("end", "throughAll"));
        var (part, cache, _) = SaveAndReopen(b);
        var r = new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context);
        Assert.Equal(0, r.Rebuilt);
        Assert.True(r.Of(h)!.FromFile);
        Assert.Contains(r.Of(h)!.Notes, n => n.Contains("Avellanado 90° para M3", StringComparison.Ordinal));
    }

    [OcctFact]
    public void A_split_box_reopens_from_the_cache_with_its_two_bodies_and_their_names()
    {
        // C3: la caché de una pieza de varios cuerpos guarda los dos sólidos y los nombres «split/above» y «below»; lo que se
        // añade después (mover la tapa por su canto) los encuentra sin regenerar lo de antes.
        var b = new PartBuilder();
        b.Extrude(b.Sketch(d => d.Rect(0, 0, 80, 60)), 30);
        string plane2 = b.Add(FeatureKinds.Plane, ("mode", "offset"), ("distance", "2"));
        b.Refs(plane2, "plane", TopoRef.Origin("xy"));
        b.Extrude(b.Sketch(d => d.Rect(2, 2, 76, 56), TopoRef.OfFeature(plane2, "plane")), 26, ("op", "cut"));
        string split = b.Add(FeatureKinds.Split, ("offset", "20"), ("keep", "both"));
        b.Refs(split, "plane", TopoRef.Origin("xy"));
        var (part, cache, before) = SaveAndReopen(b);
        var opened = new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context);
        Assert.Equal(0, opened.Rebuilt);
        Assert.True(opened.Of(split)!.FromFile);
        Assert.Equal(2, Kernel.Occt.Count(opened.Body!.Shape, SubshapeKind.Solid));
        Assert.Contains(opened.Body.Names, n => n.Feature == split && n.Role == "split" && n.Entity == "above");
        Assert.Contains(opened.Body.Names, n => n.Feature == split && n.Role == "split" && n.Entity == "below");
        Assert.Equal(PartBuilder.Volume(before), PartBuilder.Volume(opened), 1e-6);

        part.Features.Add(new Feature("F20", FeatureKinds.MoveBody) { Name = "Mover tapa" }.With("dz", "15")
            .WithRefs("bodies", TopoRef.OfBody(new TopoRef { Feature = split, Role = "split", Entity = "above" })));
        var r = new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context);
        Assert.All(r.Features, f => Assert.True(f.Status == FeatureStatus.Ok, $"{f.FeatureId}: {f.Message}"));
        Assert.Equal(45, Kernel.Occt.Bounds(r.Body!.Shape).Max.Z, 6);
    }

    [OcctFact]
    public void A_cache_entry_with_a_broken_crc_is_skipped_and_the_assembly_opens()
    {
        var session = new Unicomp.Core.Editor.EditorSession(TestCatalog.Create());
        session.Part.NewPart("Placa");
        using var file = new MemoryStream();
        session.Save(file, null);
        // Un zip cuya primera entrada es una forma de la caché con los datos comprimidos dañados; detrás, el montaje tal cual.
        using var damaged = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(damaged, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var stream = zip.CreateEntry(PartCache.Folder + "rota.brep", System.IO.Compression.CompressionLevel.Optimal).Open())
                for (int i = 0; i < 400; i++) stream.Write(System.Text.Encoding.ASCII.GetBytes($"linea {i} de la forma\n"));
            file.Position = 0;
            using var original = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true);
            foreach (var entry in original.Entries)
            {
                using var to = zip.CreateEntry(entry.FullName).Open();
                using var from = entry.Open();
                from.CopyTo(to);
            }
        }
        byte[] bytes = damaged.ToArray();
        int data = 30 + BitConverter.ToUInt16(bytes, 26) + BitConverter.ToUInt16(bytes, 28);
        bytes[data + 10] ^= 0xFF;
        Assert.Empty(UnicompFile.ReadEntries(new MemoryStream(bytes), PartCache.Folder));
        var reopened = new Unicomp.Core.Editor.EditorSession(TestCatalog.Create());
        reopened.Load(new MemoryStream(bytes));
        Assert.Single(reopened.Views.Assembly.Mechanics.PartDefinitions);
    }

    [OcctFact]
    public void The_hash_depends_on_the_part_and_on_the_regeneration_logic_version()
    {
        var b = Forty();
        string hash = PartRegenerator.FinalHash(b.Part, b.Context, Kernel.Occt.Version);
        var twin = b.Part.Clone();
        twin.Id = "PD2";
        Assert.NotEqual(hash, PartRegenerator.FinalHash(twin, b.Context, Kernel.Occt.Version));
    }
}
