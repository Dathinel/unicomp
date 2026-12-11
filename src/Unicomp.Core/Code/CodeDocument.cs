// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;

namespace Unicomp.Core.Code;

/// <summary>Línea y columna desde 0; la columna cuenta unidades UTF-16, como el LSP.</summary>
public readonly record struct TextPosition(int Line, int Column) : IComparable<TextPosition>
{
    public int CompareTo(TextPosition other) => Line != other.Line ? Line.CompareTo(other.Line) : Column.CompareTo(other.Column);

    public static bool operator <(TextPosition a, TextPosition b) => a.CompareTo(b) < 0;

    public static bool operator >(TextPosition a, TextPosition b) => a.CompareTo(b) > 0;

    public static bool operator <=(TextPosition a, TextPosition b) => a.CompareTo(b) <= 0;

    public static bool operator >=(TextPosition a, TextPosition b) => a.CompareTo(b) >= 0;
}

/// <summary>
/// Un cambio ya hecho, con el rango que tenía antes en línea y columna (lo que pide <c>didChange</c> del LSP) y la versión que deja.
/// </summary>
public sealed record TextChange(int Offset, int RemovedLength, string Removed, string Inserted, TextPosition Start, TextPosition OldEnd, int Version);

/// <summary>
/// Documento de código (diseno-micros-fisica.md §3.2): la tabla de piezas con deshacer por grupos, el final de línea y la
/// codificación del archivo tal como vinieron. Por dentro todo es '\n'; <see cref="ToBytes"/> devuelve CRLF si el archivo los traía.
/// </summary>
public sealed class CodeDocument
{
    /// <summary>Cómo se juntan los cambios en un paso de deshacer: escribir seguido, borrar seguido u otra cosa (nunca se junta).</summary>
    public enum EditKind
    {
        Other,
        Typing,
        Deleting,
    }

    private sealed record Step(int Offset, string Removed, string Inserted);

    private sealed class Group(EditKind kind, object? before)
    {
        public readonly List<Step> Steps = [];
        public int Id;
        public EditKind Kind = kind;
        public object? Before = before;
        public object? After;
        // Dónde acaba la última escritura del grupo, para saber si la siguiente letra sigue a su lado.
        public int End = -1;
        public bool LastWasSpace;
    }

    private TextBuffer _buffer;
    private readonly List<Group> _undo = [];
    private readonly List<Group> _redo = [];
    private Group? _open;
    private int _depth;
    private bool _sealed = true;
    // Cada estado del texto en la pila tiene su número (el del grupo de arriba); guardar recuerda cuál era.
    private int _savedMark;
    private int _mark;
    private int _initialMark;
    private int _nextMark = 1;

    public CodeDocument(string text = "", string? lineEnding = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        LineEnding = lineEnding ?? (text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n");
        _buffer = new TextBuffer(Normalize(text));
    }

    /// <summary>"\r\n" o "\n": el que traía el archivo (el que más se repite si venían mezclados), y el que se escribe al guardar.</summary>
    public string LineEnding { get; set; }

    /// <summary>Si el archivo empezaba con la marca UTF-8 (EF BB BF); se conserva al guardar.</summary>
    public bool Utf8Bom { get; set; }

    /// <summary>Sube con cada cambio, deshacer incluido (la «version» del LSP).</summary>
    public int Version { get; private set; }

    public int Length => _buffer.Length;

    public int LineCount => _buffer.LineCount;

    public TextBuffer Buffer => _buffer;

    /// <summary>Si hay cambios desde el último <see cref="MarkSaved()"/> (deshacer hasta ahí lo deja limpio).</summary>
    public bool Modified => _mark != _savedMark;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public event Action<TextChange>? Changed;

    /// <summary>Todo el texto, con '\n'.</summary>
    public string Text => _buffer.GetText();

    public string GetText(int offset, int length) => _buffer.GetText(offset, length);

    public char this[int offset] => _buffer[offset];

    public string GetLine(int line) => _buffer.GetLine(line);

    public int LineStart(int line) => _buffer.LineStart(line);

    public int LineLength(int line) => _buffer.LineLength(line);

    public int LineEnd(int line) => _buffer.LineStart(line) + _buffer.LineLength(line);

    public int LineOf(int offset) => _buffer.LineOf(offset);

    public TextPosition PositionOf(int offset)
    {
        int line = _buffer.LineOf(offset);
        return new TextPosition(line, offset - _buffer.LineStart(line));
    }

    /// <summary>El desplazamiento de una posición; la línea y la columna se recortan a lo que hay.</summary>
    public int OffsetOf(TextPosition position)
    {
        int line = Math.Clamp(position.Line, 0, LineCount - 1);
        return _buffer.LineStart(line) + Math.Clamp(position.Column, 0, _buffer.LineLength(line));
    }

    /// <summary>Lee un archivo de texto: UTF-8 (con o sin marca); si no es UTF-8 válido, Windows-1252 como el Arduino IDE viejo.</summary>
    public static CodeDocument FromBytes(ReadOnlySpan<byte> bytes)
    {
        bool bom = bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        if (bom) bytes = bytes[3..];
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            text = Latin1Fallback(bytes);
        }

        int crlf = 0, lf = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            if (i > 0 && text[i - 1] == '\r') crlf++; else lf++;
        }

        return new CodeDocument(text, crlf > lf ? "\r\n" : "\n") { Utf8Bom = bom };
    }

    // Windows-1252 sin la tabla de códigos (InvariantGlobalization): Latin-1 es igual salvo 0x80–0x9F, que en código fuente no salen.
    private static string Latin1Fallback(ReadOnlySpan<byte> bytes) => Encoding.Latin1.GetString(bytes);

    /// <summary>El texto como se guarda: UTF-8, el final de línea del archivo y la marca si la traía.</summary>
    public byte[] ToBytes()
    {
        string text = LineEnding == "\n" ? Text : Text.Replace("\n", LineEnding, StringComparison.Ordinal);
        byte[] body = Encoding.UTF8.GetBytes(text);
        return Utf8Bom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }

    /// <summary>Lo de ahora es lo guardado; la próxima letra ya no se junta con el paso de antes (deshacer debe poder volver aquí).</summary>
    public void MarkSaved() => MarkSaved(CaptureSaveMark());

    /// <summary>Identifica el texto que va a escribirse y separa la próxima edición del paso de deshacer guardado.</summary>
    public int CaptureSaveMark()
    {
        _sealed = true;
        return _mark;
    }

    /// <summary>Confirma la marca capturada antes de escribir, aunque entretanto se haya editado o deshecho.</summary>
    public void MarkSaved(int mark) => _savedMark = mark;

    /// <summary>Cambia todo el texto de golpe sin historia (al recargar el archivo del disco).</summary>
    public void Reset(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var old = PositionOf(Length);
        string removed = Text;
        _buffer = new TextBuffer(Normalize(text));
        _undo.Clear();
        _redo.Clear();
        _open = null;
        _depth = 0;
        _sealed = true;
        _initialMark = _mark = _savedMark = _nextMark++;
        Version++;
        Changed?.Invoke(new TextChange(0, removed.Length, removed, _buffer.GetText(), default, old, Version));
    }

    private static string Normalize(string text) =>
        text.Contains('\r', StringComparison.Ordinal) ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : text;

    /// <summary>
    /// Abre un grupo: todo lo que se cambie hasta <see cref="EndGroup"/> se deshace de una vez (varios cursores, reemplazar todo,
    /// formatear). <paramref name="before"/> es lo que devuelve deshacer para restaurar (la selección de antes). Se pueden anidar.
    /// </summary>
    /// <param name="before">Lo que devuelve deshacer para restaurar (la selección de antes).</param>
    /// <param name="kind">Escribir, borrar u otra cosa: solo se juntan los del mismo tipo.</param>
    /// <param name="merge">Seguir en el grupo anterior si es del mismo tipo y nada lo cortó (ver <see cref="ContinuesTyping"/>).</param>
    public void BeginGroup(object? before = null, EditKind kind = EditKind.Other, bool merge = false)
    {
        if (_depth++ > 0) return;
        _redo.Clear();
        if (merge && !_sealed && _open is { } open && kind != EditKind.Other && open.Kind == kind && _undo.Count > 0 && ReferenceEquals(_undo[^1], open))
        {
            _undo.RemoveAt(_undo.Count - 1);
            return;
        }

        _open = new Group(kind, before);
        _sealed = false;
    }

    public void EndGroup(object? after = null)
    {
        if (_depth == 0) throw new InvalidOperationException("EndGroup sin BeginGroup.");
        if (--_depth > 0) return;
        var group = _open!;
        group.After = after;
        if (group.Steps.Count > 0)
        {
            group.Id = _nextMark++;
            _undo.Add(group);
            _mark = group.Id;
        }

        if (group.Kind == EditKind.Other) _sealed = true;
    }

    /// <summary>Corta el grupo abierto: la próxima letra empieza otro paso de deshacer (al mover el cursor o hacer clic).</summary>
    public void BreakGroup() => _sealed = true;

    /// <summary>
    /// Si una escritura en <paramref name="offset"/> de <paramref name="text"/> puede ir en el mismo paso que la anterior: seguida,
    /// sin salto de línea, y sin empezar palabra nueva tras un espacio (como VS Code, se deshace palabra a palabra).
    /// </summary>
    public bool ContinuesTyping(int offset, string text)
    {
        if (_sealed || _open is not { Kind: EditKind.Typing } g || _undo.Count == 0 || !ReferenceEquals(_undo[^1], g)) return false;
        if (offset != g.End || text.Contains('\n', StringComparison.Ordinal)) return false;
        bool space = text.Length > 0 && char.IsWhiteSpace(text[^1]);
        return !(g.LastWasSpace && !space);
    }

    /// <summary>Lo mismo para borrar seguido hacia atrás (Retroceso) o hacia delante (Supr).</summary>
    public bool ContinuesDeleting(int offset, int length)
    {
        if (_sealed || _open is not { Kind: EditKind.Deleting } g || _undo.Count == 0 || !ReferenceEquals(_undo[^1], g)) return false;
        return offset + length == g.End || offset == g.End;
    }

    /// <summary>Cambia <paramref name="length"/> caracteres desde <paramref name="offset"/> por <paramref name="text"/>; fuera de un grupo es su propio paso.</summary>
    public void Replace(int offset, int length, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        text = Normalize(text);
        if (length == 0 && text.Length == 0) return;
        bool own = _depth == 0;
        if (own) BeginGroup();
        try
        {
            string removed = Apply(offset, length, text);
            var g = _open!;
            g.Steps.Add(new Step(offset, removed, text));
            g.End = offset + text.Length;
            g.LastWasSpace = text.Length > 0 && char.IsWhiteSpace(text[^1]);
            if (g.Kind == EditKind.Deleting) g.End = offset;
        }
        finally
        {
            if (own) EndGroup();
        }
    }

    public void Insert(int offset, string text) => Replace(offset, 0, text);

    public void Delete(int offset, int length) => Replace(offset, length, "");

    private string Apply(int offset, int length, string text)
    {
        var start = PositionOf(offset);
        var oldEnd = length == 0 ? start : PositionOf(offset + length);
        string removed = length == 0 ? "" : _buffer.GetText(offset, length);
        if (length > 0) _buffer.Delete(offset, length);
        if (text.Length > 0) _buffer.Insert(offset, text);
        Version++;
        Changed?.Invoke(new TextChange(offset, length, removed, text, start, oldEnd, Version));
        return removed;
    }

    /// <summary>Deshace el último paso; devuelve lo que se guardó como «antes» (la selección), o null si no había nada.</summary>
    public bool Undo(out object? before)
    {
        before = null;
        if (_depth > 0) throw new InvalidOperationException("Deshacer con un grupo abierto.");
        if (_undo.Count == 0) return false;
        var g = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        for (int i = g.Steps.Count - 1; i >= 0; i--)
        {
            var s = g.Steps[i];
            Apply(s.Offset, s.Inserted.Length, s.Removed);
        }

        _redo.Add(g);
        _sealed = true;
        _mark = _undo.Count > 0 ? _undo[^1].Id : _initialMark;
        before = g.Before;
        return true;
    }

    public bool Redo(out object? after)
    {
        after = null;
        if (_depth > 0) throw new InvalidOperationException("Rehacer con un grupo abierto.");
        if (_redo.Count == 0) return false;
        var g = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        foreach (var s in g.Steps) Apply(s.Offset, s.Removed.Length, s.Inserted);
        _undo.Add(g);
        _sealed = true;
        _mark = g.Id;
        after = g.After;
        return true;
    }

}
