// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Autosave;
using Unicomp.Core.Collab;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.App.Services.Documents;

public enum SaveOutcome
{
    Saved,
    /// <summary>Mientras se esperaba la miniatura terminó Nuevo, Abrir o Recuperar: no se escribió nada.</summary>
    Superseded,
    /// <summary>Al llegarle el turno, la carpeta la tenía abierta otra instancia (lo dijo quien lo comprueba): no se escribió nada.</summary>
    Blocked,
}

/// <summary>
/// El documento abierto, sin WinUI (diseno.md §3.8): ruta, versión guardada, versión de la última copia de autoguardado
/// y la copia apartada mientras se ofrece recuperarla. Guardar código, Guardar, Guardar como, el autoguardado y «No guardar» pasan por una sola
/// cola (<see cref="SerialWork"/>), en orden; cerrar espera a que se vacíe (<see cref="DrainAsync"/>). Cada turno comprueba que el
/// montaje sigue siendo el que se pidió guardar; los diálogos (elegir ruta, preguntar por los cambios) siguen en Shell.
/// </summary>
/// <remarks>Se usa desde el hilo de la interfaz: el montaje se toma ahí y solo comprimir y escribir van a otro hilo.</remarks>
public sealed class DocumentSession(EditorSession editor, AutosaveStore autosave)
{
    private readonly SerialWork _queue = new();
    private (int Electrical, int Visual) _savedVersion;
    private (int Electrical, int Visual) _autosavedVersion;
    private CircuitViews? _offered;
    private int _replacements;
    private int _openRequests;

    /// <summary>
    /// La generación del documento: sube con Nuevo, Cerrar, Recuperar, Abrir (al cargar) y «Guardar como» (al pedirlo). Lo que se pidió
    /// con una generación y acaba con otra no toca la ruta, la marca de guardado ni la de copia (ni el equipo escribe en su carpeta).
    /// </summary>
    public int Generation { get; private set; }

    public EditorSession Editor => editor;
    public AutosaveStore Autosave => autosave;
    public string? Path { get; private set; }
    public string Name => Path is null ? "Montaje sin guardar" : System.IO.Path.GetFileName(Path);
    public bool HasChanges => Version != _savedVersion;
    public bool DiskStale { get; private set; }
    public const string DiskStaleMessage = "El documento está desfasado respecto al disco. Recarga el proyecto desde disco antes de guardar o vuelve a la copia «Antes de unir».";

    /// <summary>Lo que hay en disco no se puede guardar encima (una unión de Git pendiente de revisar): solo recargar o volver.</summary>
    public void MarkDiskStale() => DiskStale = true;
    // Los programas de dentro del montaje (F2.4) cuentan como cambio visual: no rearman nada, pero hay que guardarlos.
    private (int Electrical, int Visual) Version => (editor.Views.ElectricalVersion, editor.Views.VisualVersion + editor.Code.Version);

    /// <summary>Hay un guardado de código o montaje, una copia o un descarte en la cola o escribiéndose.</summary>
    public bool Busy => _queue.Busy;

    /// <summary>Espera a que la cola se vacíe (cerrar la ventana); false si pasa <paramref name="max"/>.</summary>
    public Task<bool> DrainAsync(TimeSpan max) => _queue.DrainAsync(max);

    /// <summary>El código usa la misma cola que el montaje; Busy y el cierre incluyen también un guardado solo de sketch.</summary>
    public Task SaveCodeAsync(Func<Task> save) => _queue.Enqueue(() =>
    {
        if (DiskStale) throw new IOException(DiskStaleMessage);
        return save();
    });

    /// <summary>La preparación costosa cede la interfaz; sus resultados solo valen si el documento sigue igual.</summary>
    public Task<bool> MergeReadAsync(int generation, Func<bool> current, Action read, Action apply) =>
        MergeAsync(generation, current, read, apply, touchesDisk: false);

    /// <summary>Marca antes de tocar disco; solo una recarga completa permite guardar otra vez, incluso si falla aplicar.</summary>
    public Task<bool> MergeWriteAsync(int generation, Func<bool> current, Action write, Action apply) =>
        MergeAsync(generation, current, write, apply, touchesDisk: true);

    /// <summary>Prepara una unión sin cargar todavía un árbol que puede ser inválido; mantiene bloqueado Guardar.</summary>
    public Task<bool> MergePrepareAsync(int generation, Func<bool> current, Action write, Action apply) =>
        MergeAsync(generation, current, write, apply, touchesDisk: true, reload: false);

    /// <remarks>
    /// <paramref name="pick"/> da el número de la copia (la de la unión pendiente) y <paramref name="before"/> guarda lo de ahora y
    /// abandona la unión; los dos corren en el trabajador. Sin <paramref name="pick"/>, la última «Antes de unir».
    /// </remarks>
    public Task<bool> RestoreBeforeMergeAsync(Action? before = null, Func<int>? pick = null)
    {
        string folder = Path ?? throw new IOException("No hay proyecto abierto.");
        return MergeWriteAsync(Generation, () => Path == folder, () =>
        {
            int number = pick?.Invoke() ?? (ProjectHistory.List(folder).LastOrDefault(v => v.Name == "Antes de unir")
                ?? throw new IOException("No hay una copia «Antes de unir» en este proyecto.")).Number;
            byte[] copy = ProjectHistory.Read(folder, number);
            before?.Invoke();
            using var stream = new MemoryStream(copy);
            UnicompFolder.FromZip(stream, folder);
        }, () => { });
    }

    private Task<bool> MergeAsync(int generation, Func<bool> current, Action write, Action apply, bool touchesDisk, bool reload = true)
    {
        ArgumentNullException.ThrowIfNull(current); ArgumentNullException.ThrowIfNull(write); ArgumentNullException.ThrowIfNull(apply);
        var views = editor.Views;
        var version = Version;
        bool Current() => generation == Generation && ReferenceEquals(views, editor.Views) && version == Version && current();
        return _queue.Enqueue(async () =>
        {
            if (!Current()) return false;
            if (touchesDisk) MarkDiskStale();
            await Task.Run(write);
            if (!Current()) return false;
            bool reloaded = false;
            if (touchesDisk && reload && Path is { } path)
            {
                var load = await Task.Run(() =>
                {
                    var (bytes, _) = Read(path, acceptDisk: true);
                    using var stream = new MemoryStream(bytes);
                    return editor.PrepareLoad(stream);
                });
                if (!Current()) return false;
                load();
                // Otro montaje en memoria: lo pedido sobre el de antes (restaurar, versiones) ya no vale.
                Generation++;
                reloaded = true;
            }
            apply();
            if (reloaded)
            {
                MarkSaved(Path);
                DiskStale = false;
            }
            return true;
        });
    }

    /// <summary>Nuevo o Cerrar: montaje vacío sobre esa protoboard y sin ruta; quien llama ya preguntó por los cambios.</summary>
    public void Replace(BreadboardKind board)
    {
        editor.Clear(board);
        Replaced();
        DiskStale = false;
        MarkSaved(null);
    }

    // Una apertura que aún espera no carga encima de un Nuevo, Cerrar o Recuperar posterior (sí detrás de otra apertura: gana la última).
    private void Replaced()
    {
        Generation++;
        _replacements++;
    }

    /// <summary>Abre el archivo (o la carpeta .unicompdir, o su unicomp.json); los errores de lectura o de formato los avisa quien llama.</summary>
    public void Open(string path)
    {
        if (Busy && DiskStale) throw new IOException("Espera a que termine la operación antes de recargar.");
        _openRequests++;
        var (bytes, opened) = Read(path);
        using (var stream = new MemoryStream(bytes)) editor.Load(stream);
        Generation++;
        MarkSaved(opened);
        DiskStale = false;
    }

    /// <summary>
    /// Lo mismo sin trabar la ventana: leer (y, en una carpeta que otra instancia está guardando, esperar a que acabe) va en otro
    /// hilo; cargar el montaje, aquí.
    /// </summary>
    /// <remarks>
    /// <paramref name="acceptDisk"/>: la persona confirmó abrir lo que hay en disco tras un <see cref="ProjectMismatchException"/>.
    /// Devuelve false si no cargó porque entre tanto hubo Nuevo, Cerrar o Recuperar.
    /// </remarks>
    public Task<bool> OpenAsync(string path, bool acceptDisk = false) => OpenRequestAsync(path, acceptDisk, null);

    /// <summary>La confirmación y el reintento pertenecen a la misma apertura; esperar un diálogo no autoriza sustituir otro documento.</summary>
    public Task<bool> OpenWithConfirmationAsync(string path, Func<ProjectMismatchException, Func<bool>, Task<bool>> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);
        return OpenRequestAsync(path, acceptDisk: false, confirm);
    }

    private async Task<bool> OpenRequestAsync(string path, bool acceptDisk, Func<ProjectMismatchException, Func<bool>, Task<bool>>? confirm)
    {
        int replacements = _replacements;
        int request = ++_openRequests;
        bool Current() => replacements == _replacements && request == _openRequests;

        try
        {
            return await LoadAsync(acceptDisk);
        }
        catch (ProjectMismatchException mismatch)
        {
            // También una lectura fallida puede haberse quedado atrás. No llega al diálogo del documento nuevo.
            if (!Current()) return false;
            if (confirm is null) throw;
            if (!await confirm(mismatch, Current) || !Current()) return false;
            return await LoadAsync(accept: true);
        }

        Task<bool> LoadAsync(bool accept) => _queue.Enqueue(async () =>
        {
            // La lectura y el reintento pasan por la cola; la decisión humana queda fuera para no retener otros trabajos.
            if (!Current()) return false;
            var (load, opened) = await Task.Run(() =>
            {
                var (bytes, file) = Read(path, accept);
                using var stream = new MemoryStream(bytes);
                return (editor.PrepareLoad(stream), file);
            });
            if (!Current()) return false;
            load();
            Generation++;
            MarkSaved(opened);
            DiskStale = false;
            return true;
        });
    }

    private static (byte[] Bytes, string Path) Read(string path, bool acceptDisk = false)
    {
        if (!UnicompFolder.IsProject(path)) return (File.ReadAllBytes(path), path);
        string folder = UnicompFolder.FolderOf(path);
        using var zip = UnicompFolder.OpenAsZip(folder, acceptDisk);
        return (zip.ToArray(), folder);
    }

    /// <summary>
    /// Guarda en <paramref name="path"/> el montaje que la persona tenía delante al pedirlo (<paramref name="views"/>) con la
    /// miniatura que produzca <paramref name="thumbnail"/>; si al llegarle el turno o al volver de una espera el montaje ya es otro,
    /// no escribe. La ruta se fija al encolar: un Guardar que llegue detrás de un «Guardar como» aún en marcha va a la ruta nueva.
    /// <paramref name="allowed"/>, si se da, se mira justo antes de escribir (el candado de otra instancia pudo llegar mientras tanto).
    /// </summary>
    public Task<SaveOutcome> SaveAsync(string path, CircuitViews views, Func<Task<byte[]?>> thumbnail, Func<bool>? allowed = null,
        Func<Task<bool>>? allowedAsync = null, Func<Task>? prepare = null, Action<string>? validateWrite = null)
    {
        ArgumentNullException.ThrowIfNull(thumbnail);
        if (DiskStale) return Task.FromResult(SaveOutcome.Blocked);
        path = System.IO.Path.GetFullPath(path);
        string? before = Path;
        if (ReferenceEquals(views, editor.Views) && path != Path)
        {
            Path = path;
            Generation++;
        }
        int generation = Generation;
        // Si el turno no llega a escribir, el documento vuelve a su ruta (si nadie abrió, creó ni guardó como entre tanto) y la copia
        // de autoguardado que se hiciera con la ruta nueva se va: no queda nada que recuperar de un «Guardar como» que no fue.
        SaveOutcome Undo(SaveOutcome outcome)
        {
            if (generation == Generation && before != path)
            {
                autosave.Discard(path);
                Path = before;
            }
            return outcome;
        }
        return _queue.Enqueue(async () =>
        {
            if (DiskStale) return Undo(SaveOutcome.Blocked);
            if (!ReferenceEquals(views, editor.Views)) return Undo(SaveOutcome.Superseded);
            // El destino ya quedó reservado al encolar; guardar código no retrasa esa reserva ni bloquea la interfaz.
            if (prepare is not null) await prepare();
            if (!ReferenceEquals(views, editor.Views)) return Undo(SaveOutcome.Superseded);
            byte[]? png = await thumbnail();
            if (!ReferenceEquals(views, editor.Views)) return Undo(SaveOutcome.Superseded);
            if (allowed is not null && !allowed()) return Undo(SaveOutcome.Blocked);
            if (allowedAsync is not null && !await allowedAsync()) return Undo(SaveOutcome.Blocked);
            if (!ReferenceEquals(views, editor.Views)) return Undo(SaveOutcome.Superseded);
            // El montaje se toma aquí; se comprime y se escribe en otro hilo: en una carpeta compartida guardar puede esperar a que
            // otra instancia termine el suyo (cerrojo de la carpeta), y esa espera no puede congelar la ventana.
            var write = editor.PrepareSave(png);
            var version = Version;
            try
            {
                await Task.Run(() =>
                {
                    // Primero a memoria: si guardar falla, el archivo que ya había no queda truncado.
                    using var memory = new MemoryStream();
                    write(memory);
                    if (UnicompFolder.IsFolderPath(path))
                    {
                        // Proyecto en carpeta (E0): el mismo zip repartido en archivos; solo se reescribe lo que cambió.
                        memory.Position = 0;
                        UnicompFolder.FromZip(memory, path, validateWrite);
                    }
                    else
                    {
                        AppDataPaths.WriteAtomic(path, stream => memory.WriteTo(stream), validateWrite);
                    }
                });
            }
            catch
            {
                Undo(SaveOutcome.Blocked);
                throw;
            }
            // Mientras se escribía terminó Nuevo o Abrir: lo escrito es el montaje de antes; el de ahora no queda marcado como guardado.
            if (!ReferenceEquals(views, editor.Views)) return SaveOutcome.Superseded;
            // Lo guardado ya no necesita copia (tampoco la de la ruta anterior tras «Guardar como»).
            autosave.Discard(before);
            autosave.Discard(path);
            // Detrás viene un «Guardar como» (u otro documento): la ruta y la marca son ya suyas.
            if (generation != Generation) return SaveOutcome.Saved;
            MarkSaved(path, version);
            _autosavedVersion = _savedVersion;
            return SaveOutcome.Saved;
        });
    }

    /// <summary>
    /// El temporizador: copia si hay cambios sin guardar distintos de la última copia; <c>true</c> si escribió. El montaje se toma en
    /// su turno de la cola y se comprime y escribe en otro hilo (una copia no reaparece después de guardar ni de «No guardar»).
    /// </summary>
    public Task<bool> WriteAutosaveAsync()
    {
        if (DiskStale || !HasChanges || Version == _autosavedVersion) return Task.FromResult(false);
        return _queue.Enqueue(async () =>
        {
            if (DiskStale || !HasChanges || Version == _autosavedVersion) return false;
            var version = Version;
            var mark = _autosavedVersion;
            int generation = Generation;
            string? path = Path;
            var write = editor.PrepareSave(null);
            await Task.Run(() => autosave.Write(path, write));
            // Mientras se copiaba, «No guardar», un guardado u otro documento movió la marca: no se pisa (la copia volvería).
            if (generation == Generation && mark == _autosavedVersion) _autosavedVersion = version;
            return true;
        }, key: "autoguardado");
    }

    /// <summary>Si hay una copia más nueva que el documento, la aparta (el temporizador no la pisa mientras se decide) y dice de cuándo es.</summary>
    public DateTime? RecoverableCopy()
    {
        if (autosave.NewerCopy(Path) is not { } when) return null;
        autosave.Hold(Path);
        _offered = editor.Views;
        return when;
    }

    /// <summary>Recuperar: carga la copia sobre el documento si sigue siendo el ofrecido (misma ruta y mismo montaje) y lo deja con cambios: Guardar la escribe donde estaba.</summary>
    public bool Recover(string? path)
    {
        if (DiskStale) return false;
        if (path != Path || !ReferenceEquals(_offered, editor.Views)) return false;
        using (var stream = File.OpenRead(autosave.Restore(path))) editor.Load(stream);
        Replaced();
        _savedVersion = (-1, -1);
        _autosavedVersion = Version;
        return true;
    }

    /// <summary>«No guardar»: la persona ya decidió, la copia también se va, detrás de lo que haya en la cola (una copia en marcha no reaparece).</summary>
    public Task DiscardChanges()
    {
        string? path = Path;
        // Lo de ahora ya está decidido: el autoguardado no lo copia (un tic durante el cierre dejaba una copia que se ofrecía al abrir).
        _autosavedVersion = Version;
        return _queue.Enqueue(() =>
        {
            autosave.Discard(path);
            return Task.CompletedTask;
        });
    }

    private void MarkSaved(string? path, (int Electrical, int Visual)? version = null)
    {
        Path = path;
        // Con la versión que se escribió: lo editado durante la escritura sigue contando como cambio sin guardar.
        _savedVersion = version ?? Version;
        _autosavedVersion = default;
    }
}
