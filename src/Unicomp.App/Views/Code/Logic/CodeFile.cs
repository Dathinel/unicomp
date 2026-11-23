using Unicomp.Core.Code;

namespace Unicomp.App.Views.Code.Logic;

/// <summary>
/// Un archivo abierto en la pestaña Código, sin WinUI: el documento con su edición, colores y plegado, sus diagnósticos por
/// fuente (arduino-cli al compilar; el LSP de F2.3 al escribir), los tokens semánticos, los puntos de parada y dónde estaba la
/// vista. El control <c>CodeEditor</c> enseña uno a la vez; cambiar de pestaña no pierde el deshacer ni el desplazamiento.
/// </summary>
public sealed class CodeFile
{
    private readonly Dictionary<string, List<CodeDiagnostic>> _diagnostics = new(StringComparer.Ordinal);
    private List<CodeDiagnostic> _merged = [];

    private readonly Action<string, byte[]> _write;
    private readonly object _writeGate = new();
    private long _saveRequest;
    private long _writtenRequest;

    public CodeFile(string path, CodeDocument document, int tabSize = 2, Action<string, byte[]>? write = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(document);
        Path = System.IO.Path.GetFullPath(path);
        Document = document;
        _write = write ?? WriteBytes;
        Editing = new CodeEditing(document, tabSize);
        Highlighter = new CodeHighlighter(document, string.Equals(System.IO.Path.GetExtension(path), ".py", StringComparison.OrdinalIgnoreCase));
        Folding = new CodeFolding(document);
        Editing.LineStep = Folding.Step;
        document.Changed += OnChanged;
    }

    public string Path { get; private set; }

    public string Name => System.IO.Path.GetFileName(Path);

    public CodeDocument Document { get; }

    public CodeEditing Editing { get; }

    public CodeHighlighter Highlighter { get; }

    public CodeFolding Folding { get; }

    /// <summary>Todos los diagnósticos de este archivo, de todas las fuentes, por posición.</summary>
    public IReadOnlyList<CodeDiagnostic> Diagnostics => _merged;

    /// <summary>Los tokens del LSP (F2.3); vacíos, manda el léxico propio.</summary>
    public IReadOnlyList<SemanticToken> SemanticTokens { get; private set; } = [];

    /// <summary>Sube cuando cambian los tokens semánticos (el control rehace los colores de las líneas).</summary>
    public int SemanticVersion { get; private set; }

    /// <summary>Líneas con punto de parada (desde 0); los usa el depurador de F3.</summary>
    public SortedSet<int> Breakpoints { get; } = [];

    /// <summary>Desplazamiento de la vista en DIP, para volver al mismo sitio al cambiar de pestaña.</summary>
    public double ScrollX { get; set; }

    public double ScrollY { get; set; }

    public event Action? DiagnosticsChanged;

    public static CodeFile Load(string path, int tabSize = 2) => new(path, CodeDocument.FromBytes(File.ReadAllBytes(path)), tabSize);

    /// <summary>Escribe el archivo (con su final de línea y codificación) y lo marca como guardado; primero a un temporal.</summary>
    public void Save()
    {
        WriteSnapshot(Document.ToBytes(), ++_saveRequest);
        Document.MarkSaved();
    }

    /// <summary>Toma el texto en la interfaz; escribe fuera de ella y no marca como guardadas las ediciones posteriores.</summary>
    public async Task SaveAsync()
    {
        byte[] bytes = Document.ToBytes();
        int version = Document.Version;
        long request = ++_saveRequest;
        await Task.Run(() => WriteSnapshot(bytes, request));
        if (Document.Version == version && request == _saveRequest) Document.MarkSaved();
    }

    private void WriteSnapshot(byte[] bytes, long request)
    {
        lock (_writeGate)
        {
            // Un guardado síncrono más reciente pudo adelantarse al trabajo que aún esperaba un hilo.
            if (request < _writtenRequest) return;
            _write(Path, bytes);
            _writtenRequest = request;
        }
    }

    private static void WriteBytes(string path, byte[] bytes)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.unicomp-tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>Sustituye los diagnósticos de una fuente por los que traen este archivo (los de otros archivos se ignoran).</summary>
    public void SetDiagnostics(string source, IEnumerable<CodeDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(diagnostics);
        _diagnostics[source] = [.. diagnostics.Where(d => SameFile(d.File))];
        Merge();
    }

    public bool SameFile(string file) =>
        string.Equals(System.IO.Path.GetFullPath(file), Path, StringComparison.OrdinalIgnoreCase);

    public void SetSemanticTokens(IReadOnlyList<SemanticToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        SemanticTokens = tokens;
        SemanticVersion++;
    }

    /// <summary>
    /// El tramo de la línea que subraya un diagnóstico: hasta su fin si lo trae o, si no, la palabra (o el signo) de la columna.
    /// Siempre al menos un carácter visible: al final de la línea, el anterior.
    /// </summary>
    public (int Line, int Start, int End) Span(CodeDiagnostic d)
    {
        ArgumentNullException.ThrowIfNull(d);
        int line = Math.Clamp(d.Start.Line, 0, Document.LineCount - 1);
        int length = Document.LineLength(line);
        int start = Math.Clamp(d.Start.Column, 0, length);
        int end;
        if (d.End is { } e && e.Line == d.Start.Line && e.Column > start) end = Math.Min(e.Column, length);
        else if (d.End is { } multi && multi.Line > d.Start.Line) end = length;
        else
        {
            var (ws, we) = Editing.WordAt(Document.LineStart(line) + start);
            end = we - Document.LineStart(line);
            if (ws - Document.LineStart(line) != start || end <= start) end = start + 1;
        }

        if (end > length && length > 0)
        {
            end = length;
            start = Math.Min(start, length - 1);
        }

        return (line, start, Math.Max(end, start));
    }

    /// <summary>El diagnóstico más grave que toca esa posición (para el texto al pasar el ratón), o null.</summary>
    public CodeDiagnostic? DiagnosticAt(TextPosition position)
    {
        return _merged.Where(d =>
        {
            var (line, s, e) = Span(d);
            return line == position.Line && position.Column >= s && position.Column <= Math.Max(e, s + 1);
        }).OrderBy(d => d.Severity).FirstOrDefault();
    }

    /// <summary>El siguiente (o anterior) diagnóstico desde una posición, dando la vuelta (F8 y Mayús+F8).</summary>
    public CodeDiagnostic? NextDiagnostic(TextPosition from, bool backward = false)
    {
        if (_merged.Count == 0) return null;
        var ordered = _merged.OrderBy(d => d.Start).ToList();
        return backward
            ? ordered.LastOrDefault(d => d.Start < from) ?? ordered[^1]
            : ordered.FirstOrDefault(d => d.Start > from) ?? ordered[0];
    }

    private void Merge()
    {
        _merged = [.. _diagnostics.Values.SelectMany(d => d).OrderBy(d => d.Start).ThenBy(d => d.Severity)];
        DiagnosticsChanged?.Invoke();
    }

    // Al escribir, los diagnósticos de debajo se corren con su línea (siguen apuntando a su código hasta la siguiente compilación).
    private void OnChanged(TextChange change)
    {
        int added = 0;
        foreach (char c in change.Inserted) if (c == '\n') added++;
        int delta = added - (change.OldEnd.Line - change.Start.Line);
        if (delta != 0)
        {
            var moved = Breakpoints.Select(l => l > change.Start.Line ? l + delta : l).Where(l => l >= 0 && l < Document.LineCount).ToList();
            Breakpoints.Clear();
            foreach (int l in moved) Breakpoints.Add(l);
        }

        if (_merged.Count == 0 || (delta == 0 && change.RemovedLength == 0)) return;
        bool any = false;
        foreach (var (_, list) in _diagnostics)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var d = list[i];
                // Lo que estaba en el tramo borrado se va con él.
                if (change.RemovedLength > 0 && d.Start >= change.Start && d.Start < change.OldEnd)
                {
                    list.RemoveAt(i--);
                    any = true;
                    continue;
                }

                if (delta == 0 || d.Start < change.OldEnd || d.Start.Line == change.Start.Line) continue;
                any = true;
                list[i] = d with
                {
                    Start = d.Start with { Line = d.Start.Line + delta },
                    End = d.End is { } e ? e with { Line = e.Line + delta } : null,
                };
            }
        }

        if (any) Merge();
    }
}
