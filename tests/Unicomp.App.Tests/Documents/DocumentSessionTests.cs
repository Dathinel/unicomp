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
        await doc.DiscardChanges();
        Assert.Null(doc.RecoverableCopy());
    }

    /// <summary>Ronda E0: el proyecto en carpeta se guarda, se abre (por la carpeta o por su unicomp.json), sale en Recientes con su miniatura y el autoguardado lo compara con su último archivo.</summary>
    [Fact]
    public async Task A_folder_project_saves_reopens_and_autosaves_like_a_file()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("grupo" + UnicompFolder.Extension);
        string r = doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        string uid = doc.Editor.Views.Circuit.Component(r).Uid;
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, () => Task.FromResult<byte[]?>([1, 2, 3])));
        Assert.True(File.Exists(Path.Combine(folder, "circuito.json")));
        Assert.Equal("grupo.unicompdir", doc.Name);

        var other = Create(dir);
        other.Open(Path.Combine(folder, UnicompFolder.IndexFile));
        Assert.Equal(Path.GetFullPath(folder), other.Path);
        Assert.Equal(uid, other.Editor.Views.Circuit.Component(r).Uid);
        Assert.False(other.HasChanges);

        var recent = Unicomp.App.Views.Start.Logic.RecentList.Build([folder], other.Autosave);
        Assert.True(recent[0].Exists);
        Assert.Equal([1, 2, 3], recent[0].Thumbnail);
        Assert.Null(recent[0].Recoverable);

        // Una copia de autoguardado más nueva que el último archivo del proyecto se ofrece; una más vieja, no.
        other.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.True(await other.WriteAutosaveAsync());
        File.SetLastWriteTime(other.Autosave.PathFor(other.Path), DateTime.Now.AddMinutes(5));
        Assert.NotNull(other.Autosave.NewerCopy(other.Path));
        File.SetLastWriteTime(other.Autosave.PathFor(other.Path), DateTime.Now.AddDays(-5));
        Assert.Null(other.Autosave.NewerCopy(other.Path));
    }

    /// <summary>Revisión ucreve1d de E1: guardar en una carpeta que otra instancia está guardando espera fuera del hilo que llama (la interfaz).</summary>
    [Fact]
    public async Task Saving_to_a_folder_that_another_instance_is_saving_waits_off_the_calling_thread()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("p" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Task<SaveOutcome> saving;
        using (new FileStream(Path.Combine(folder, ".unicomp-guardar.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            saving = doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
            Assert.False(saving.IsCompleted);
            await Task.Delay(300);
            Assert.False(saving.IsCompleted);
        }
        Assert.Equal(SaveOutcome.Saved, await saving);
        Assert.Equal(2, UnicompFolder.Load(folder).Circuit.Components.Count);
    }

    private static FileStream HoldSaves(string folder) =>
        new(Path.Combine(folder, ".unicomp-guardar.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    /// <summary>Quinta revisión (M5): «Guardar como» a B en vuelo y luego «Guardar»: los dos van a B y el documento queda en B.</summary>
    [Fact]
    public async Task Save_after_a_save_as_still_in_flight_goes_to_the_new_folder()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a" + UnicompFolder.Extension), b = dir.File("b" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        Directory.CreateDirectory(b);
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Task<SaveOutcome> first, second;
        using (HoldSaves(b))
        {
            first = doc.SaveAsync(b, doc.Editor.Views, NoThumbnail);
            doc.Editor.Views.AddComponent("r330", new Point2(30, 10));
            second = doc.SaveAsync(doc.Path!, doc.Editor.Views, NoThumbnail);
            await Task.Delay(200);
        }
        await Task.WhenAll(first, second);
        Assert.Equal(b, doc.Path);
        Assert.Equal(3, UnicompFolder.Load(b).Circuit.Components.Count);
        Assert.Single(UnicompFolder.Load(a).Circuit.Components);
    }

    /// <summary>Quinta revisión (M2): abrir una carpeta mientras otro proceso tiene el cerrojo de guardar (sin estar guardando) no espera.</summary>
    [Fact]
    public async Task Opening_a_folder_whose_save_lock_is_held_does_not_wait()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("p" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
        var other = Create(dir);
        using (HoldSaves(folder))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            other.Open(folder);
            Assert.True(clock.ElapsedMilliseconds < 1000, $"tardó {clock.ElapsedMilliseconds} ms");
        }
        Assert.Single(other.Editor.Views.Circuit.Components);
    }

    /// <summary>Quinta revisión (M1 y M4): cerrar espera al guardado en vuelo, y «No guardar» va detrás de él en la misma cola.</summary>
    [Fact]
    public async Task Closing_and_discarding_wait_for_the_save_in_flight()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string folder = dir.File("p" + UnicompFolder.Extension);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Task<SaveOutcome> saving;
        Task discarding;
        using (HoldSaves(folder))
        {
            saving = doc.SaveAsync(folder, doc.Editor.Views, NoThumbnail);
            discarding = doc.DiscardChanges();
            Assert.True(doc.Busy);
            Assert.False(await doc.DrainAsync(TimeSpan.FromMilliseconds(300)));
            Assert.False(discarding.IsCompleted);
        }
        Assert.True(await doc.DrainAsync(TimeSpan.FromSeconds(10)));
        Assert.True(saving.IsCompletedSuccessfully && discarding.IsCompletedSuccessfully);
        Assert.Equal(2, UnicompFolder.Load(folder).Circuit.Components.Count);
        Assert.False(doc.Busy);
    }

    /// <summary>La cola de escritura: en orden, sin descartar nada, y lo igual que aún no terminó no se repite (el doble clic).</summary>
    [Fact]
    public async Task The_serial_work_runs_in_order_and_does_not_repeat_a_pending_job()
    {
        var work = new SerialWork();
        var order = new List<string>();
        var gate = new TaskCompletionSource();
        var first = work.Enqueue(async () => { await gate.Task; order.Add("uno"); });
        var twice = work.Enqueue(() => { order.Add("dos"); return Task.CompletedTask; }, "comentar|hola");
        var again = work.Enqueue(() => { order.Add("dos otra vez"); return Task.CompletedTask; }, "comentar|hola");
        var other = work.Enqueue(() => { order.Add("tres"); return Task.CompletedTask; }, "comentar|adiós");
        Assert.Same(twice, again);
        gate.SetResult();
        await Task.WhenAll(first, twice, other);
        Assert.Equal(["uno", "dos", "tres"], order);
        // Un trabajo que falla no para a los de detrás.
        var failing = work.Enqueue(() => Task.FromException(new IOException("ocupado")));
        var after = work.Enqueue(() => { order.Add("cuatro"); return Task.CompletedTask; });
        await Assert.ThrowsAsync<IOException>(() => failing);
        await after;
        Assert.Equal("cuatro", order[^1]);
    }

    /// <summary>Sexta revisión (5): un «Guardar como» que acaba bloqueado deja el documento donde estaba.</summary>
    [Fact]
    public async Task A_save_as_that_ends_blocked_leaves_the_document_where_it_was()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp"), b = dir.File("b.unicomp");
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.Equal(SaveOutcome.Blocked, await doc.SaveAsync(b, doc.Editor.Views, NoThumbnail, allowed: () => false));
        Assert.Equal(a, doc.Path);
        Assert.False(File.Exists(b));
    }

    /// <summary>Sexta revisión (6): tras «No guardar», un tic del autoguardado (en el cierre) no deja copia que recuperar.</summary>
    [Fact]
    public async Task An_autosave_tick_after_discarding_writes_no_copy()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string a = dir.File("a.unicomp");
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(a, doc.Editor.Views, NoThumbnail));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        await doc.DiscardChanges();
        Assert.False(await doc.WriteAutosaveAsync());
        Assert.Null(doc.RecoverableCopy());
    }

    /// <summary>Sexta revisión (7): dos aperturas seguidas: gana la última elegida, no la que acaba antes.</summary>
    [Fact]
    public async Task Of_two_opens_in_a_row_the_last_chosen_wins()
    {
        using var dir = new TempDirectory();
        var doc = Create(dir);
        string slow = dir.File("lento" + UnicompFolder.Extension), quick = dir.File("rapido.unicomp");
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        doc.Editor.Views.AddComponent("r330", new Point2(20, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(slow, doc.Editor.Views, NoThumbnail));
        doc.Replace(BreadboardKind.Points830);
        doc.Editor.Views.AddComponent("r330", new Point2(10, 10));
        Assert.Equal(SaveOutcome.Saved, await doc.SaveAsync(quick, doc.Editor.Views, NoThumbnail));
        // La carpeta lenta tiene su índice a medio llegar (otra instancia guardando): su lectura tarda.
        string index = Path.Combine(slow, UnicompFolder.IndexFile);
        string good = File.ReadAllText(index);
        File.WriteAllText(index, good.Replace("\"huellas\": {", "\"huellas\": {\n    \"falta.json\": \"0\",", StringComparison.Ordinal));
        var first = doc.OpenAsync(slow);
        var second = doc.OpenAsync(quick);
        await Task.Delay(300);
        File.WriteAllText(index, good);
        await Task.WhenAll(first, second);
        Assert.Equal(quick, doc.Path);
        Assert.Single(doc.Editor.Views.Circuit.Components);
    }
}
