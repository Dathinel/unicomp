using Unicomp.App.Services.Autosave;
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
}

/// <summary>
/// El documento abierto, sin WinUI (diseno.md §3.8): ruta, versión guardada, versión de la última copia de autoguardado
/// y la copia apartada mientras se ofrece recuperarla. Guardar va de uno en uno y comprueba tras cada espera que el
/// montaje sigue siendo el que se pidió guardar; los diálogos (elegir ruta, preguntar por los cambios) siguen en Shell.
/// </summary>
public sealed class DocumentSession(EditorSession editor, AutosaveStore autosave)
{
    private Task _saving = Task.CompletedTask;
    private (int Electrical, int Visual) _savedVersion;
    private (int Electrical, int Visual) _autosavedVersion;
    private CircuitViews? _offered;

    public EditorSession Editor => editor;
    public AutosaveStore Autosave => autosave;
    public string? Path { get; private set; }
    public string Name => Path is null ? "Montaje sin guardar" : System.IO.Path.GetFileName(Path);
    public bool HasChanges => Version != _savedVersion;
    // Los programas de dentro del montaje (F2.4) cuentan como cambio visual: no rearman nada, pero hay que guardarlos.
    private (int Electrical, int Visual) Version => (editor.Views.ElectricalVersion, editor.Views.VisualVersion + editor.Code.Version);

    /// <summary>Nuevo o Cerrar: montaje vacío sobre esa protoboard y sin ruta; quien llama ya preguntó por los cambios.</summary>
    public void Replace(BreadboardKind board)
    {
        editor.Clear(board);
        MarkSaved(null);
    }

    /// <summary>Abre el archivo (o la carpeta .unicompdir, o su unicomp.json); los errores de lectura o de formato los avisa quien llama.</summary>
    public void Open(string path)
    {
        if (UnicompFolder.IsProject(path))
        {
            string folder = UnicompFolder.FolderOf(path);
            using (var zip = UnicompFolder.OpenAsZip(folder)) editor.Load(zip);
            MarkSaved(folder);
            return;
        }

        using (var stream = File.OpenRead(path)) editor.Load(stream);
        MarkSaved(path);
    }

    /// <summary>
    /// Guarda en <paramref name="path"/> el montaje que la persona tenía delante al pedirlo (<paramref name="views"/>) con la
    /// miniatura que produzca <paramref name="thumbnail"/>; si al volver de una espera el montaje ya es otro, no escribe.
    /// </summary>
    public async Task<SaveOutcome> SaveAsync(string path, CircuitViews views, Func<Task<byte[]?>> thumbnail)
    {
        ArgumentNullException.ThrowIfNull(thumbnail);
        Task previous = _saving;
        var turn = new TaskCompletionSource();
        _saving = turn.Task;
        try
        {
            await previous;
            if (!ReferenceEquals(views, editor.Views)) return SaveOutcome.Superseded;
            byte[]? png = await thumbnail();
            if (!ReferenceEquals(views, editor.Views)) return SaveOutcome.Superseded;
            // El montaje se toma aquí; se comprime y se escribe en otro hilo: en una carpeta compartida guardar puede esperar a que
            // otra instancia termine el suyo (cerrojo de la carpeta), y esa espera no puede congelar la ventana.
            var write = editor.PrepareSave(png);
            var version = Version;
            await Task.Run(() =>
            {
                // Primero a memoria: si guardar falla, el archivo que ya había no queda truncado.
                using var memory = new MemoryStream();
                write(memory);
                if (UnicompFolder.IsFolderPath(path))
                {
                    // Proyecto en carpeta (E0): el mismo zip repartido en archivos; solo se reescribe lo que cambió.
                    memory.Position = 0;
                    UnicompFolder.FromZip(memory, path);
                }
                else
                {
                    File.WriteAllBytes(path, memory.ToArray());
                }
            });
            // Mientras se escribía terminó Nuevo o Abrir: lo escrito es el montaje de antes; el de ahora no queda marcado como guardado.
            if (!ReferenceEquals(views, editor.Views)) return SaveOutcome.Superseded;
            // Lo guardado ya no necesita copia (tampoco la de la ruta anterior tras «Guardar como»).
            autosave.Discard(Path);
            MarkSaved(path, version);
            _autosavedVersion = _savedVersion;
            return SaveOutcome.Saved;
        }
        finally
        {
            turn.SetResult();
        }
    }

    /// <summary>
    /// El temporizador: copia si hay cambios sin guardar distintos de la última copia; <c>true</c> si escribió. El montaje se toma aquí y
    /// se comprime y escribe en otro hilo, en la misma cola que Guardar (una copia no reaparece después de guardar).
    /// </summary>
    public async Task<bool> WriteAutosaveAsync()
    {
        if (!HasChanges || Version == _autosavedVersion) return false;
        Task previous = _saving;
        var turn = new TaskCompletionSource();
        _saving = turn.Task;
        try
        {
            await previous;
            if (!HasChanges || Version == _autosavedVersion) return false;
            var version = Version;
            string? path = Path;
            var write = editor.PrepareSave(null);
            await Task.Run(() => autosave.Write(path, write));
            _autosavedVersion = version;
            return true;
        }
        finally
        {
            turn.SetResult();
        }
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
        if (path != Path || !ReferenceEquals(_offered, editor.Views)) return false;
        using (var stream = File.OpenRead(autosave.Restore(path))) editor.Load(stream);
        _savedVersion = (-1, -1);
        _autosavedVersion = Version;
        return true;
    }

    /// <summary>«No guardar»: la persona ya decidió, la copia también se va.</summary>
    public void DiscardChanges() => autosave.Discard(Path);

    private void MarkSaved(string? path, (int Electrical, int Visual)? version = null)
    {
        Path = path;
        // Con la versión que se escribió: lo editado durante la escritura sigue contando como cambio sin guardar.
        _savedVersion = version ?? Version;
        _autosavedVersion = default;
    }
}
