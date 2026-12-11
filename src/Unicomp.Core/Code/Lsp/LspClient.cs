// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace Unicomp.Core.Code.Lsp;

/// <summary>
/// El cliente LSP de la pestaña Código (diseno-micros-fisica.md §3.3, ronda F2.3) sobre una <see cref="JsonRpcConnection"/>: con
/// <c>arduino-language-server</c> (que arranca <c>clangd</c>) da autocompletado, ayuda, firmas, definición, renombrar, tokens
/// semánticos y los errores mientras se escribe. Los archivos se abren con <see cref="Open"/> y cada cambio de su
/// <see cref="CodeDocument"/> va como <c>didChange</c> incremental; los diagnósticos llegan por <see cref="Diagnostics"/>.
/// </summary>
public sealed class LspClient : ICodeIntelligence, IAsyncDisposable
{
    // Lo que el cliente sabe hacer: texto llano (sin snippets), documentación en Markdown, firmas con desplazamientos. Sin
    // «semanticTokens»: con esa capacidad arduino-language-server (Arduino IDE 2.3) no contesta a initialize (medido el 16-nov);
    // los colores siguen siendo los del léxico propio y DecodeTokens queda para un servidor que los dé.
    private const string Capabilities = """
        {
          "general": { "positionEncodings": ["utf-16"] },
          "window": { "workDoneProgress": true },
          "workspace": { "workspaceFolders": true, "configuration": true, "applyEdit": false },
          "textDocument": {
            "synchronization": { "didSave": true, "dynamicRegistration": false },
            "completion": { "completionItem": { "snippetSupport": false, "documentationFormat": ["markdown", "plaintext"], "labelDetailsSupport": true, "insertReplaceSupport": false }, "contextSupport": true },
            "hover": { "contentFormat": ["markdown", "plaintext"] },
            "signatureHelp": { "signatureInformation": { "documentationFormat": ["markdown", "plaintext"], "parameterInformation": { "labelOffsetSupport": true }, "activeParameterSupport": true } },
            "definition": { "linkSupport": false },
            "rename": { "prepareSupport": false },
            "publishDiagnostics": { "relatedInformation": false, "versionSupport": true }
          }
        }
        """;

    private static readonly JsonElement NullParams = JsonDocument.Parse("null").RootElement.Clone();

    private readonly JsonRpcConnection _rpc;
    private readonly string _root;
    private readonly ConcurrentDictionary<string, (CodeDocument Document, Action<TextChange> Handler)> _open = new(StringComparer.OrdinalIgnoreCase);
    private char[] _triggers = ['.', '>', ':'];
    private string[] _tokenTypes = [];

    public LspClient(JsonRpcConnection rpc, string rootFolder)
    {
        ArgumentNullException.ThrowIfNull(rpc);
        ArgumentException.ThrowIfNullOrEmpty(rootFolder);
        _rpc = rpc;
        _root = Path.GetFullPath(rootFolder);
        rpc.Notification += OnNotification;
        rpc.ServerRequest = OnServerRequest;
        rpc.Closed += e => Closed?.Invoke(e);
    }

    /// <summary>Los diagnósticos de un archivo (ruta completa) tal como los publicó el servidor: sustituyen a los anteriores.</summary>
    public event Action<string, IReadOnlyList<CodeDiagnostic>>? Diagnostics;

    /// <summary>El servidor salió o la conexión se rompió.</summary>
    public event Action<Exception?>? Closed;

    /// <summary>Mensajes del servidor (<c>window/logMessage</c>, <c>window/showMessage</c>, progreso), para la salida.</summary>
    public event Action<string>? Log;

    public bool IsReady { get; private set; }

    public bool IsClosed => _rpc.IsClosed;

    public bool SupportsSemanticTokens => _tokenTypes.Length > 0;

    public IReadOnlyCollection<char> CompletionTriggers => _triggers;

    public static string ToUri(string path) => new Uri(Path.GetFullPath(path)).AbsoluteUri;

    /// <summary>La ruta de un <c>file://</c>, admita la letra de unidad escapada (<c>file:///d%3A/…</c>, como VS Code) o no.</summary>
    public static string FromUri(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return uri;
        string rest = Uri.UnescapeDataString(uri["file:".Length..]).TrimStart('/');
        // file:///C:/x → C:/x; file://servidor/x → \\servidor\x
        if (rest.Length >= 2 && rest[1] == ':') return Path.GetFullPath(rest.Replace('/', '\\'));
        return uri.StartsWith("file:////", StringComparison.Ordinal) || !uri.StartsWith("file:///", StringComparison.Ordinal)
            ? @"\\" + rest.Replace('/', '\\') : "/" + rest;
    }

    /// <summary><c>initialize</c> e <c>initialized</c>: lee los caracteres de disparo y la leyenda de los tokens.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        _rpc.Start();
        using var caps = JsonDocument.Parse(Capabilities);
        var init = new InitializeParams(Environment.ProcessId, new ClientInfo("Unicomp", null), ToUri(_root), _root, caps.RootElement.Clone(),
            [new WorkspaceFolder(ToUri(_root), Path.GetFileName(_root))]);
        var result = await _rpc.RequestAsync("initialize", init, LspJsonContext.Default.InitializeParams, cancellationToken).ConfigureAwait(false);
        if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("capabilities", out var server))
        {
            if (server.TryGetProperty("completionProvider", out var cp) && cp.ValueKind == JsonValueKind.Object
                && cp.TryGetProperty("triggerCharacters", out var tc) && tc.ValueKind == JsonValueKind.Array)
                _triggers = [.. tc.EnumerateArray().Select(t => t.GetString()).Where(t => t is { Length: 1 }).Select(t => t![0]).Distinct()];
            if (server.TryGetProperty("semanticTokensProvider", out var sp) && sp.ValueKind == JsonValueKind.Object
                && sp.TryGetProperty("legend", out var legend) && legend.TryGetProperty("tokenTypes", out var types))
                _tokenTypes = [.. types.EnumerateArray().Select(t => t.GetString() ?? "")];
        }

        await _rpc.NotifyAsync("initialized").ConfigureAwait(false);
        IsReady = true;
    }

    /// <summary>Abre el archivo en el servidor (<c>didOpen</c>) y le manda cada cambio del documento; abrirlo dos veces no hace nada.</summary>
    public void Open(string file, CodeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        string path = Path.GetFullPath(file);
        if (_open.ContainsKey(path)) return;
        string uri = ToUri(path);
        void Handler(TextChange change) => _ = _rpc.NotifyAsync("textDocument/didChange", Change(uri, change), LspJsonContext.Default.DidChangeTextDocumentParams);
        if (!_open.TryAdd(path, (document, Handler))) return;
        _ = _rpc.NotifyAsync("textDocument/didOpen", new DidOpenTextDocumentParams(new TextDocumentItem(uri, LanguageOf(path), document.Version, document.Text)),
            LspJsonContext.Default.DidOpenTextDocumentParams);
        document.Changed += Handler;
    }

    /// <summary>El <c>didChange</c> incremental de un cambio del documento: el tramo de antes y el texto nuevo.</summary>
    public static DidChangeTextDocumentParams Change(string uri, TextChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var range = new LspRange(new LspPosition(change.Start.Line, change.Start.Column), new LspPosition(change.OldEnd.Line, change.OldEnd.Column));
        return new DidChangeTextDocumentParams(new VersionedTextDocumentIdentifier(uri, change.Version), [new TextDocumentContentChangeEvent(range, change.Inserted)]);
    }

    public void Close(string file)
    {
        string path = Path.GetFullPath(file);
        if (!_open.TryRemove(path, out var entry)) return;
        entry.Document.Changed -= entry.Handler;
        _ = _rpc.NotifyAsync("textDocument/didClose", new DidCloseTextDocumentParams(new TextDocumentIdentifier(ToUri(path))), LspJsonContext.Default.DidCloseTextDocumentParams);
    }

    public bool IsOpen(string file) => _open.ContainsKey(Path.GetFullPath(file));

    /// <summary>Tras guardar en el disco (el servidor recompila la base de datos de compilación).</summary>
    public void Saved(string file) =>
        _ = _rpc.NotifyAsync("textDocument/didSave", new DidSaveTextDocumentParams(new TextDocumentIdentifier(ToUri(file))), LspJsonContext.Default.DidSaveTextDocumentParams);

    public static string LanguageOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".c" => "c",
        ".py" => "python",
        ".ino" => "cpp", // arduino-language-server habla del .ino como C++, igual que el Arduino IDE 2
        _ => "cpp",
    };

    private void Ensure(string file, CodeDocument document)
    {
        if (!IsOpen(file)) Open(file, document);
    }

    private static TextDocumentPositionParams At(string file, TextPosition p) => new(new TextDocumentIdentifier(ToUri(file)), new LspPosition(p.Line, p.Column));

    public async Task<IReadOnlyList<CompletionItem>> CompleteAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsReady) return [];
        Ensure(file, document);
        string line = document.GetLine(Math.Clamp(position.Line, 0, document.LineCount - 1));
        char before = position.Column > 0 && position.Column <= line.Length ? line[position.Column - 1] : '\0';
        var context = _triggers.Contains(before) ? new CompletionContext(2, before.ToString()) : new CompletionContext(1, null);
        var p = new CompletionParams(new TextDocumentIdentifier(ToUri(file)), new LspPosition(position.Line, position.Column), context);
        var result = await _rpc.RequestAsync("textDocument/completion", p, LspJsonContext.Default.CompletionParams, cancellationToken).ConfigureAwait(false);
        CompletionIncomplete = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("isIncomplete", out var inc) && inc.ValueKind == JsonValueKind.True;
        return ParseCompletion(result);
    }

    public bool CompletionIncomplete { get; private set; }

    /// <summary>El resultado de <c>completion</c> (una lista o un <c>CompletionList</c>) en propuestas del editor.</summary>
    public static IReadOnlyList<CompletionItem> ParseCompletion(JsonElement result)
    {
        IReadOnlyList<LspCompletionItem>? items = result.ValueKind switch
        {
            JsonValueKind.Array => result.Deserialize(LspJsonContext.Default.LspCompletionItemArray),
            JsonValueKind.Object => result.Deserialize(LspJsonContext.Default.LspCompletionList)?.Items,
            _ => null,
        };
        if (items is null) return [];
        var list = new List<CompletionItem>(items.Count);
        foreach (var i in items)
        {
            string label = i.Label.Trim().TrimStart('•').Trim();
            // clangd 14 no da labelDetails: la firma va en la etiqueta («begin(…)», «requestFrom(uint16_t address, size_t size)»).
            string? signature = i.LabelDetails?.Detail;
            if (signature is null && i.FilterText is { Length: > 0 } filter && label.Length > filter.Length && label.StartsWith(filter, StringComparison.Ordinal))
            {
                signature = label[filter.Length..];
                label = filter;
            }

            string? insert = i.InsertText;
            int? start = null;
            if (i.TextEdit is { ValueKind: JsonValueKind.Object } te)
            {
                insert = te.TryGetProperty("newText", out var nt) ? nt.GetString() : insert;
                var range = te.TryGetProperty("range", out var r) ? r : te.TryGetProperty("insert", out var ins) ? ins : default;
                if (range.ValueKind == JsonValueKind.Object && range.TryGetProperty("start", out var s) && s.TryGetProperty("character", out var ch)) start = ch.GetInt32();
            }

            string? detail = (signature, i.Detail) switch
            {
                ({ Length: > 0 } sig, { Length: > 0 } d) => $"{sig} → {d}",
                ({ Length: > 0 } sig, _) => sig,
                (_, { Length: > 0 } d) => d,
                _ => i.LabelDetails?.Description,
            };
            list.Add(new CompletionItem(label, Kind(i.Kind), detail, Text(i.Documentation), insert is null || insert == label ? null : insert.Trim(), start, i.SortText));
        }

        return list;
    }

    private static CompletionKind Kind(int? kind) => kind switch
    {
        2 or 4 => CompletionKind.Method,
        3 => CompletionKind.Function,
        5 or 10 => CompletionKind.Field,
        6 or 25 => CompletionKind.Variable,
        7 or 8 or 13 or 22 => CompletionKind.Type,
        14 => CompletionKind.Keyword,
        15 => CompletionKind.Snippet,
        17 or 19 => CompletionKind.File,
        20 or 21 => CompletionKind.Constant,
        _ => CompletionKind.Text,
    };

    /// <summary>El texto de una documentación del LSP: una cadena, un <c>MarkupContent</c> o una lista de <c>MarkedString</c>.</summary>
    public static string? Text(JsonElement? value)
    {
        if (value is not { } v) return null;
        switch (v.ValueKind)
        {
            case JsonValueKind.String: return v.GetString();
            case JsonValueKind.Object: return v.TryGetProperty("value", out var s) ? s.GetString() : null;
            case JsonValueKind.Array:
                var b = new StringBuilder();
                foreach (var part in v.EnumerateArray())
                {
                    if (Text(part) is not { Length: > 0 } t) continue;
                    if (b.Length > 0) b.Append("\n\n");
                    b.Append(t);
                }

                return b.ToString();
            default: return null;
        }
    }

    public async Task<HoverInfo?> HoverAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsReady) return null;
        Ensure(file, document);
        var result = await _rpc.RequestAsync("textDocument/hover", At(file, position), LspJsonContext.Default.TextDocumentPositionParams, cancellationToken).ConfigureAwait(false);
        if (result.ValueKind != JsonValueKind.Object || result.Deserialize(LspJsonContext.Default.LspHover) is not { } hover) return null;
        string? text = Text(hover.Contents)?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return hover.Range is { } r && r.Start.Line == r.End.Line ? new HoverInfo(text, r.Start.Character, r.End.Character) : new HoverInfo(text);
    }

    public async Task<SignatureInfo?> SignatureAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsReady) return null;
        Ensure(file, document);
        var result = await _rpc.RequestAsync("textDocument/signatureHelp", At(file, position), LspJsonContext.Default.TextDocumentPositionParams, cancellationToken).ConfigureAwait(false);
        return result.ValueKind == JsonValueKind.Object ? ParseSignature(result.Deserialize(LspJsonContext.Default.LspSignatureHelp)) : null;
    }

    public static SignatureInfo? ParseSignature(LspSignatureHelp? help)
    {
        if (help is null || help.Signatures.Count == 0) return null;
        var s = help.Signatures[Math.Clamp(help.ActiveSignature ?? 0, 0, help.Signatures.Count - 1)];
        var parameters = new List<(int, int)>();
        foreach (var p in s.Parameters ?? [])
        {
            if (p.Label.ValueKind == JsonValueKind.Array && p.Label.GetArrayLength() == 2)
            {
                int a = p.Label[0].GetInt32(), b = p.Label[1].GetInt32();
                parameters.Add((a, b - a));
            }
            else if (p.Label.ValueKind == JsonValueKind.String && p.Label.GetString() is { Length: > 0 } text)
            {
                int at = s.Label.IndexOf(text, StringComparison.Ordinal);
                parameters.Add(at >= 0 ? (at, text.Length) : (0, 0));
            }
        }

        int active = s.ActiveParameter ?? help.ActiveParameter ?? 0;
        return new SignatureInfo(s.Label, parameters, active, Text(s.Documentation));
    }

    public async Task<CodeLocation?> DefinitionAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsReady) return null;
        Ensure(file, document);
        var result = await _rpc.RequestAsync("textDocument/definition", At(file, position), LspJsonContext.Default.TextDocumentPositionParams, cancellationToken).ConfigureAwait(false);
        var location = result.ValueKind switch
        {
            JsonValueKind.Object => result.Deserialize(LspJsonContext.Default.LspLocation),
            JsonValueKind.Array => result.Deserialize(LspJsonContext.Default.ListLspLocation)?.FirstOrDefault(),
            _ => null,
        };
        return location is null ? null : new CodeLocation(FromUri(location.Uri), Pos(location.Range.Start), Pos(location.Range.End));
    }

    private static TextPosition Pos(LspPosition p) => new(p.Line, p.Character);

    public async Task<IReadOnlyList<CodeEdit>> RenameAsync(CodeDocument document, string file, TextPosition position, string newName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsReady) return [];
        Ensure(file, document);
        var p = new RenameParams(new TextDocumentIdentifier(ToUri(file)), new LspPosition(position.Line, position.Column), newName);
        var result = await _rpc.RequestAsync("textDocument/rename", p, LspJsonContext.Default.RenameParams, cancellationToken).ConfigureAwait(false);
        return result.ValueKind == JsonValueKind.Object ? Edits(result.Deserialize(LspJsonContext.Default.LspWorkspaceEdit)) : [];
    }

    public static IReadOnlyList<CodeEdit> Edits(LspWorkspaceEdit? edit)
    {
        var list = new List<CodeEdit>();
        if (edit is null) return list;
        foreach (var (uri, edits) in edit.Changes ?? new Dictionary<string, IReadOnlyList<LspTextEdit>>())
            list.AddRange(edits.Select(e => new CodeEdit(FromUri(uri), Pos(e.Range.Start), Pos(e.Range.End), e.NewText)));
        foreach (var d in edit.DocumentChanges ?? [])
            list.AddRange(d.Edits.Select(e => new CodeEdit(FromUri(d.TextDocument.Uri), Pos(e.Range.Start), Pos(e.Range.End), e.NewText)));
        return list;
    }

    /// <summary>Los tokens semánticos del archivo entero (vacío si el servidor no los da).</summary>
    public async Task<IReadOnlyList<SemanticToken>> SemanticTokensAsync(CodeDocument document, string file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!IsReady || !SupportsSemanticTokens) return [];
        Ensure(file, document);
        var p = new SemanticTokensParams(new TextDocumentIdentifier(ToUri(file)));
        var result = await _rpc.RequestAsync("textDocument/semanticTokens/full", p, LspJsonContext.Default.SemanticTokensParams, cancellationToken).ConfigureAwait(false);
        return result.ValueKind == JsonValueKind.Object ? DecodeTokens(result.Deserialize(LspJsonContext.Default.LspSemanticTokens)?.Data ?? [], _tokenTypes) : [];
    }

    /// <summary>
    /// Los tokens en formato relativo (cinco enteros por token: línea relativa, columna relativa a la del anterior en la misma
    /// línea, longitud, tipo, modificadores) en colores del editor; los tipos que el léxico propio ya pinta bien no se pisan.
    /// </summary>
    public static IReadOnlyList<SemanticToken> DecodeTokens(IReadOnlyList<int> data, IReadOnlyList<string> legend)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(legend);
        var tokens = new List<SemanticToken>(data.Count / 5);
        int line = 0, column = 0;
        for (int i = 0; i + 4 < data.Count; i += 5)
        {
            if (data[i] > 0) column = 0;
            line += data[i];
            column += data[i + 1];
            string type = data[i + 3] >= 0 && data[i + 3] < legend.Count ? legend[data[i + 3]] : "";
            CodeTokenKind? kind = type switch
            {
                "type" or "class" or "enum" or "interface" or "struct" or "typeParameter" or "namespace" => CodeTokenKind.Type,
                "function" or "method" => CodeTokenKind.Function,
                "macro" or "enumMember" => CodeTokenKind.ArduinoConstant,
                "variable" or "parameter" or "property" => CodeTokenKind.Text,
                _ => null,
            };
            if (kind is { } k) tokens.Add(new SemanticToken(line, column, data[i + 2], k));
        }

        return tokens;
    }

    private void OnNotification(string method, JsonElement parameters)
    {
        switch (method)
        {
            case "textDocument/publishDiagnostics":
                if (parameters.Deserialize(LspJsonContext.Default.PublishDiagnosticsParams) is not { } p) return;
                string file = FromUri(p.Uri);
                Diagnostics?.Invoke(file, [.. p.Diagnostics.Select(d => ToDiagnostic(file, d))]);
                break;
            case "window/logMessage" or "window/showMessage":
                if (parameters.TryGetProperty("message", out var m) && m.GetString() is { Length: > 0 } text) Log?.Invoke(text);
                break;
        }
    }

    public static CodeDiagnostic ToDiagnostic(string file, LspDiagnostic d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var severity = d.Severity switch { 2 => DiagnosticSeverity.Warning, 3 => DiagnosticSeverity.Information, 4 => DiagnosticSeverity.Hint, _ => DiagnosticSeverity.Error };
        var end = Pos(d.Range.End);
        // clangd junta las notas en el mensaje («…\nnote: …») y añade « (fix available)»: la primera línea es el mensaje.
        string message = d.Message.Replace(" (fix available)", "", StringComparison.Ordinal);
        int cut = message.IndexOf('\n', StringComparison.Ordinal);
        string? context = cut < 0 ? null : message[(cut + 1)..].Replace('\n', ' ').Trim();
        return new CodeDiagnostic(file, Pos(d.Range.Start), end == Pos(d.Range.Start) ? null : end, severity, cut < 0 ? message : message[..cut],
            d.Source is { Length: > 0 } s ? s : "clangd", context is { Length: > 0 } ? context : null);
    }

    // workspace/configuration pide una lista: un null por elemento; lo demás (registros, progreso) se acepta con null.
    private static string? OnServerRequest(string method, JsonElement parameters) =>
        method == "workspace/configuration" && parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array
            ? "[" + string.Join(',', Enumerable.Repeat("null", items.GetArrayLength())) + "]"
            : null;

    /// <summary><c>shutdown</c> y <c>exit</c> (espera poco: si el servidor no contesta, el proceso se mata fuera).</summary>
    public async Task ShutdownAsync()
    {
        foreach (string f in _open.Keys) Close(f);
        if (_rpc.IsClosed) return;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _rpc.RequestAsync("shutdown", NullParams, LspJsonContext.Default.JsonElement, timeout.Token).ConfigureAwait(false);
            await _rpc.NotifyAsync("exit", emptyObject: false).ConfigureAwait(false);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or JsonRpcException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        await _rpc.DisposeAsync().ConfigureAwait(false);
    }
}
