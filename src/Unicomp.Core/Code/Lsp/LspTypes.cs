// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Unicomp.Core.Code.Lsp;

// Los mensajes del LSP 3.17 que usa la pestaña Código (diseno-micros-fisica.md §3.3), con el generador de fuente. Lo que el
// protocolo deja con varias formas (la documentación, el resultado de completion o de definition) se lee como JsonElement.

public sealed record LspPosition(int Line, int Character);

public sealed record LspRange(LspPosition Start, LspPosition End);

public sealed record TextDocumentIdentifier(string Uri);

public sealed record VersionedTextDocumentIdentifier(string Uri, int Version);

public sealed record TextDocumentItem(string Uri, string LanguageId, int Version, string Text);

public sealed record DidOpenTextDocumentParams(TextDocumentItem TextDocument);

/// <summary>Un cambio: con <see cref="Range"/> es incremental; sin él, el texto entero.</summary>
public sealed record TextDocumentContentChangeEvent(LspRange? Range, string Text);

public sealed record DidChangeTextDocumentParams(VersionedTextDocumentIdentifier TextDocument, IReadOnlyList<TextDocumentContentChangeEvent> ContentChanges);

public sealed record DidCloseTextDocumentParams(TextDocumentIdentifier TextDocument);

public sealed record DidSaveTextDocumentParams(TextDocumentIdentifier TextDocument);

public sealed record TextDocumentPositionParams(TextDocumentIdentifier TextDocument, LspPosition Position);

public sealed record CompletionContext(int TriggerKind, string? TriggerCharacter);

public sealed record CompletionParams(TextDocumentIdentifier TextDocument, LspPosition Position, CompletionContext? Context);

public sealed record RenameParams(TextDocumentIdentifier TextDocument, LspPosition Position, string NewName);

public sealed record SemanticTokensParams(TextDocumentIdentifier TextDocument);

public sealed record WorkspaceFolder(string Uri, string Name);

public sealed record ClientInfo(string Name, string? Version);

public sealed record InitializeParams(int ProcessId, ClientInfo ClientInfo, string RootUri, string RootPath, JsonElement Capabilities, IReadOnlyList<WorkspaceFolder> WorkspaceFolders, string Locale = "es");

public sealed record LspDiagnostic(LspRange Range, int? Severity, string Message, string? Source, JsonElement? Code);

public sealed record PublishDiagnosticsParams(string Uri, int? Version, IReadOnlyList<LspDiagnostic> Diagnostics);

public sealed record LspLocation(string Uri, LspRange Range);

public sealed record LspTextEdit(LspRange Range, string NewText);

public sealed record LspCompletionItemLabelDetails(string? Detail, string? Description);

public sealed record LspCompletionItem(
    string Label,
    int? Kind,
    string? Detail,
    JsonElement? Documentation,
    string? InsertText,
    JsonElement? TextEdit,
    string? SortText,
    string? FilterText,
    LspCompletionItemLabelDetails? LabelDetails);

public sealed record LspCompletionList(bool IsIncomplete, IReadOnlyList<LspCompletionItem> Items);

public sealed record LspParameterInformation(JsonElement Label, JsonElement? Documentation);

public sealed record LspSignatureInformation(string Label, JsonElement? Documentation, IReadOnlyList<LspParameterInformation>? Parameters, int? ActiveParameter);

public sealed record LspSignatureHelp(IReadOnlyList<LspSignatureInformation> Signatures, int? ActiveSignature, int? ActiveParameter);

public sealed record LspHover(JsonElement Contents, LspRange? Range);

public sealed record LspSemanticTokens(IReadOnlyList<int> Data);

public sealed record LspWorkspaceEdit(IReadOnlyDictionary<string, IReadOnlyList<LspTextEdit>>? Changes, IReadOnlyList<LspTextDocumentEdit>? DocumentChanges);

public sealed record LspTextDocumentEdit(VersionedTextDocumentIdentifier TextDocument, IReadOnlyList<LspTextEdit> Edits);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InitializeParams))]
[JsonSerializable(typeof(DidOpenTextDocumentParams))]
[JsonSerializable(typeof(DidChangeTextDocumentParams))]
[JsonSerializable(typeof(DidCloseTextDocumentParams))]
[JsonSerializable(typeof(DidSaveTextDocumentParams))]
[JsonSerializable(typeof(TextDocumentPositionParams))]
[JsonSerializable(typeof(CompletionParams))]
[JsonSerializable(typeof(RenameParams))]
[JsonSerializable(typeof(SemanticTokensParams))]
[JsonSerializable(typeof(PublishDiagnosticsParams))]
[JsonSerializable(typeof(LspLocation))]
[JsonSerializable(typeof(List<LspLocation>))]
[JsonSerializable(typeof(LspTextEdit))]
[JsonSerializable(typeof(LspCompletionItem[]))]
[JsonSerializable(typeof(LspCompletionList))]
[JsonSerializable(typeof(LspSignatureHelp))]
[JsonSerializable(typeof(LspHover))]
[JsonSerializable(typeof(LspSemanticTokens))]
[JsonSerializable(typeof(LspWorkspaceEdit))]
[JsonSerializable(typeof(JsonElement))]
public sealed partial class LspJsonContext : JsonSerializerContext;
