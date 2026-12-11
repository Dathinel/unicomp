// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Code;

public enum CompletionKind
{
    Text,
    Keyword,
    Function,
    Method,
    Variable,
    Field,
    Constant,
    Type,
    Snippet,
    File,
}

/// <summary>
/// Una propuesta de autocompletado. Sin <see cref="ReplaceStart"/> sustituye la palabra que hay a la izquierda del cursor; con él,
/// desde esa columna de la línea. <see cref="InsertText"/> null: se pone <see cref="Label"/>.
/// </summary>
public sealed record CompletionItem(string Label, CompletionKind Kind = CompletionKind.Text, string? Detail = null, string? Documentation = null, string? InsertText = null, int? ReplaceStart = null, string? SortText = null);

/// <summary>Lo que se enseña al dejar el ratón encima: texto (Markdown sencillo del LSP) y, si se sabe, el tramo de la línea al que se refiere.</summary>
public sealed record HoverInfo(string Text, int? StartColumn = null, int? EndColumn = null);

/// <summary>La firma de la llamada en curso («analogRead(uint8_t pin)») con el parámetro activo, para la ayuda de parámetros.</summary>
public sealed record SignatureInfo(string Label, IReadOnlyList<(int Start, int Length)> Parameters, int ActiveParameter, string? Documentation = null);

/// <summary>Un sitio en un archivo (ir a la definición, referencias).</summary>
public sealed record CodeLocation(string File, TextPosition Start, TextPosition End);

/// <summary>Un cambio de texto en un archivo (lo que devuelve renombrar o una corrección del servidor).</summary>
public sealed record CodeEdit(string File, TextPosition Start, TextPosition End, string NewText);

/// <summary>Un tramo coloreado por el servidor (tokens semánticos del LSP): manda sobre el color del léxico propio.</summary>
public readonly record struct SemanticToken(int Line, int Column, int Length, CodeTokenKind Kind);

/// <summary>
/// La inteligencia que se enchufa al editor (diseno-micros-fisica.md §3.3, ronda F2.3): el cliente LSP con
/// <c>arduino-language-server</c> y <c>clangd</c> la implementa sin tocar el control. El control la llama al escribir un carácter de
/// <see cref="CompletionTriggers"/> o con Ctrl+Espacio, al parar el ratón, al abrir paréntesis y con F12; los diagnósticos y los
/// tokens semánticos no se piden: llegan cuando el servidor quiere y se ponen con <c>CodeEditor.SetDiagnostics</c> y
/// <c>CodeEditor.SetSemanticTokens</c>. Cada llamada recibe el documento y su <see cref="CodeDocument.Version"/> actual; los
/// cambios del texto, para <c>didChange</c>, salen de <see cref="CodeDocument.Changed"/>.
/// </summary>
public interface ICodeIntelligence
{
    /// <summary>Los caracteres que abren el autocompletado solos (en C++: «.», «&gt;» de «-&gt;» y «:» de «::»).</summary>
    IReadOnlyCollection<char> CompletionTriggers { get; }

    /// <summary>
    /// La última lista de autocompletado venía recortada (clangd da las 100 mejores): al seguir escribiendo hay que pedirla otra vez
    /// en vez de filtrar la que se tiene.
    /// </summary>
    bool CompletionIncomplete => false;

    Task<IReadOnlyList<CompletionItem>> CompleteAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken);

    Task<HoverInfo?> HoverAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken);

    Task<SignatureInfo?> SignatureAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken);

    Task<CodeLocation?> DefinitionAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken);

    /// <summary>Cambiar el nombre del símbolo de esa posición (F2): los cambios en todos los archivos del proyecto.</summary>
    Task<IReadOnlyList<CodeEdit>> RenameAsync(CodeDocument document, string file, TextPosition position, string newName, CancellationToken cancellationToken);
}

/// <summary>
/// Lo que hay sin LSP: completa las palabras de Arduino (<see cref="ArduinoWords"/>) y los identificadores del propio archivo, y
/// va a la definición de una función o variable del archivo por su declaración. Es lo que usa la pestaña Código hasta F2.3 y
/// cuando el servidor no arranca.
/// </summary>
public sealed class WordIntelligence : ICodeIntelligence
{
    private static readonly char[] Triggers = ['.'];

    public IReadOnlyCollection<char> CompletionTriggers => Triggers;

    public Task<IReadOnlyList<CompletionItem>> CompleteAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        string line = document.GetLine(Math.Clamp(position.Line, 0, document.LineCount - 1));
        int col = Math.Clamp(position.Column, 0, line.Length);
        int start = col;
        while (start > 0 && (char.IsLetterOrDigit(line[start - 1]) || line[start - 1] == '_')) start--;
        string prefix = line[start..col];
        // Tras un punto el miembro depende del tipo: eso es del LSP; aquí no se adivina.
        if (start > 0 && line[start - 1] == '.') return Task.FromResult<IReadOnlyList<CompletionItem>>([]);
        var words = new SortedDictionary<string, CompletionKind>(StringComparer.Ordinal);
        foreach (string w in ArduinoWords.All) words[w] = Kind(w);
        // Las 1500 líneas de alrededor bastan (lo que se usa suele estar cerca) y escribir en un archivo de 10 000 no se nota.
        var tokens = new List<CodeToken>();
        int first = Math.Max(0, position.Line - 750), last = Math.Min(document.LineCount, position.Line + 750);
        var state = LexState.Normal;
        for (int l = first; l < last; l++)
        {
            tokens.Clear();
            state = CppLexer.Tokenize(document.GetLine(l), state, tokens);
            string text = document.GetLine(l);
            foreach (var t in tokens)
            {
                if (t.Kind is not (CodeTokenKind.Text or CodeTokenKind.Function) || t.Length < 3) continue;
                if (l == position.Line && t.Start == start) continue; // la palabra que se está escribiendo
                words.TryAdd(text.Substring(t.Start, t.Length), t.Kind == CodeTokenKind.Function ? CompletionKind.Function : CompletionKind.Variable);
            }
        }

        var items = words.Where(w => w.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && w.Key != prefix)
            .OrderBy(w => w.Key.StartsWith(prefix, StringComparison.Ordinal) ? 0 : 1).ThenBy(w => w.Key, StringComparer.OrdinalIgnoreCase)
            .Take(200).Select(w => new CompletionItem(w.Key, w.Value)).ToList();
        return Task.FromResult<IReadOnlyList<CompletionItem>>(items);
    }

    private static CompletionKind Kind(string word) => CppLexer.Classify(word) switch
    {
        CodeTokenKind.Keyword => CompletionKind.Keyword,
        CodeTokenKind.Type => CompletionKind.Type,
        CodeTokenKind.ArduinoConstant => CompletionKind.Constant,
        _ => CompletionKind.Function,
    };

    public Task<HoverInfo?> HoverAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken) => Task.FromResult<HoverInfo?>(null);

    public Task<SignatureInfo?> SignatureAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken) => Task.FromResult<SignatureInfo?>(null);

    /// <summary>La primera línea que declara el nombre: «tipo nombre(» o «tipo nombre =»/«;» al principio de la línea, o un #define.</summary>
    public Task<CodeLocation?> DefinitionAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        var editing = new CodeEditing(document);
        var (s, e) = editing.WordAt(document.OffsetOf(position));
        string name = document.GetText(s, e - s);
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_')) return Task.FromResult<CodeLocation?>(null);
        var pattern = new System.Text.RegularExpressions.Regex(
            $@"^\s*(?:#define\s+(?<n>{name})\b|(?:(?:static|const|volatile|unsigned|signed|inline|constexpr|struct|enum|class)\s+)*[A-Za-z_][\w:<>]*[\s\*&]+(?<n>{name})\s*(?:\(|=|;|\[))",
            System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
        for (int l = 0; l < document.LineCount; l++)
        {
            var m = pattern.Match(document.GetLine(l));
            if (!m.Success) continue;
            var g = m.Groups["n"];
            return Task.FromResult<CodeLocation?>(new CodeLocation(file, new TextPosition(l, g.Index), new TextPosition(l, g.Index + g.Length)));
        }

        return Task.FromResult<CodeLocation?>(null);
    }

    /// <summary>Sin LSP, renombrar es reemplazar la palabra entera en este archivo fuera de cadenas y comentarios.</summary>
    public Task<IReadOnlyList<CodeEdit>> RenameAsync(CodeDocument document, string file, TextPosition position, string newName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(newName);
        var (s, e) = new CodeEditing(document).WordAt(document.OffsetOf(position));
        string name = document.GetText(s, e - s);
        var edits = new List<CodeEdit>();
        if (name.Length == 0 || !(char.IsLetter(name[0]) || name[0] == '_') || !IsIdentifier(newName)) return Task.FromResult<IReadOnlyList<CodeEdit>>(edits);
        var highlighter = new CodeHighlighter(document);
        var tokens = new List<CodeToken>();
        for (int l = 0; l < document.LineCount; l++)
        {
            highlighter.Tokens(l, tokens);
            string text = document.GetLine(l);
            foreach (var t in tokens)
                if (t.Kind is CodeTokenKind.Text or CodeTokenKind.Function && t.Length == name.Length && string.CompareOrdinal(text, t.Start, name, 0, name.Length) == 0)
                    edits.Add(new CodeEdit(file, new TextPosition(l, t.Start), new TextPosition(l, t.Start + t.Length), newName));
        }

        return Task.FromResult<IReadOnlyList<CodeEdit>>(edits);
    }

    /// <summary>Un identificador válido de C++ que no es palabra reservada.</summary>
    public static bool IsIdentifier(string name) =>
        name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !ArduinoWords.Keywords.Contains(name) && !ArduinoWords.Types.Contains(name);
}