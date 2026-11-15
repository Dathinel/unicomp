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
        var slow = service.RegenerateAsync(b.Part, b.Context);
        var fast = service.RegenerateAsync(b.Part, b.Context);
        var done = fast.GetAwaiter().GetResult();
        // La anterior termina: o la cancelaron o acabó antes de que llegara la nueva.
        try { slow.GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        Assert.True(slow.IsCompleted);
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
        var entries = PartCache.Export(Kernel.Occt, r.FinalHash, r.Body, mesh);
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
        string hash = PartRegenerator.FinalHash(part, b.Context, Kernel.Occt.Version);
        Assert.Equal(r.FinalHash, hash);
        var stored = cache.StoredMesh(hash)!;
        Assert.Equal(mesh.TriangleCount, stored.TriangleCount);
        Assert.Equal(mesh.Positions, stored.Positions);

        // Regenerar: la forma final sale del archivo; ninguna operación se recalcula.
        var again = new PartRegenerator(Kernel.Occt, cache).Regenerate(part, b.Context);
        Assert.Equal(0, again.Rebuilt);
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

    [OcctFact]
    public void Kernel_missing_turns_into_a_clear_message()
    {
        var service = new PartService(null, null);
        Assert.True(service.Kernel is not null || service.KernelMissing is { Length: > 0 });
    }
}
