using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Autosave;
using Unicomp.App.Services.Documents;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;

namespace Unicomp.App.Tests.Documents;

/// <summary>Revisión 0+A (P1) y estructura de la revisión B: el documento sin WinUI, con el guardado serializado que comprueba el montaje tras cada espera.</summary>
public sealed class DocumentSessionTests
{
    private static DocumentSession Create(TempDirectory dir)
    {
        var down = new Vector3(0, -1, 0);
        var resistor = new ComponentDefinition("r330", "Resistencia 330", "basicos", "R",
            [new PinDefinition("1", PinKind.Leg, new Vector3(0, 0, 0), down), new PinDefinition("2", PinKind.Leg, new Vector3(0, 0, 0), down)],
            new(ElectricalModel.Resistor, 330), new(SymbolKind.Resistor));
        return new DocumentSession(new EditorSession(new ComponentCatalog(1, [resistor])), new AutosaveStore(dir.File("autoguardado")));
    }

    private static Task<byte[]?> NoThumbnail() => Task.FromResult<byte[]?>(null);

    private static int ComponentsIn(string path)
    {
        using var stream = File.OpenRead(path);
        return UnicompFile.Load(stream).Circuit.Components.Count;
    }

    [Fact]
    public async Task Save_does_not_write_the_new_assembly_over_the_old_path_when_new_finishes_meanwhile()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp");
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.True(doc.HasChanges);
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        Assert.Equal(a, doc.Path);
        Assert.Equal("a.unicomp", doc.Name);
        Assert.False(doc.HasChanges);

        // Guardar espera la miniatura; entre medias termina Nuevo: el montaje vacío no pisa a.unicomp.
        var thumbnail = new TaskCompletionSource<byte[]?>();
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        var saving = doc.SaveAsync(a, doc.Editor.Views, () => thumbnail.Task);
        doc.Replace(BreadboardKind.Points400);
        thumbnail.SetResult(null);
        Assert.Equal(SaveOutcome.Superseded, await saving);
        Assert.Equal(1, ComponentsIn(a));
        Assert.Null(doc.Path);
        Assert.False(doc.HasChanges);

        // Y un guardado pedido con un montaje que ya no es el abierto tampoco escribe.
        var old = doc.Editor.Views;
        doc.Replace(BreadboardKind.Points830);
        Assert.Equal(SaveOutcome.Superseded, await doc.SaveAsync(a, old, NoThumbnail));
        Assert.Equal(1, ComponentsIn(a));
    }

    [Fact]
    public async Task Saves_run_one_at_a_time()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp");
        var first = new TaskCompletionSource<byte[]?>();
        bool secondAsked = false;
        var saving = doc.SaveAsync(a, doc.Editor.Views, () => first.Task);
        var second = doc.SaveAsync(a, doc.Editor.Views, () => { secondAsked = true; return NoThumbnail(); });
        await Task.Yield();
        Assert.False(secondAsked);
        first.SetResult(null);
        Assert.Equal(SaveOutcome.Saved, await saving);
        Assert.Equal(SaveOutcome.Saved, await second);
        Assert.True(secondAsked);
        Assert.Equal(0, ComponentsIn(a));
    }

    [Fact]
    public async Task Autosave_copies_only_new_changes_and_recovery_needs_the_same_document()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        Assert.False(await doc.WriteAutosaveAsync());
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.True(await doc.WriteAutosaveAsync());
        Assert.False(await doc.WriteAutosaveAsync());
        Assert.NotNull(doc.RecoverableCopy());

        // Nuevo después de la oferta: Recuperar ya no es para este montaje; ofrecida otra vez, sí.
        doc.Replace(BreadboardKind.Points830);
        Assert.False(doc.Recover(null));
        Assert.Empty(doc.Editor.Views.Circuit.Components);
        Assert.NotNull(doc.RecoverableCopy());
        Assert.True(doc.Recover(null));
        Assert.Single(doc.Editor.Views.Circuit.Components);
        Assert.True(doc.HasChanges);

        // Guardar borra la copia; «No guardar» también.
        string a = dir.File("a.unicomp");
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        Assert.Null(doc.RecoverableCopy());
        Assert.False(await doc.WriteAutosaveAsync());
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.True(await doc.WriteAutosaveAsync());
        doc.DiscardChanges();
        Assert.Null(doc.RecoverableCopy());
    }
}
