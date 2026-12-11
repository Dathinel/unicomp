// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Code;
using Unicomp.Core.Code.Lsp;

namespace Unicomp.App.Views.Code.Logic;

/// <summary>
/// La inteligencia que ve el editor de la pestaña Código: la del LSP (<c>arduino-language-server</c> + <c>clangd</c>, F2.3) cuando
/// está listo, y mientras tanto, o si se cae o tarda, la de las palabras de Arduino. Encima, dentro del pin de una llamada, los
/// pines de la placa (<see cref="BoardPins"/>) con lo que tiene cada uno.
/// </summary>
public sealed class CodeIntelligenceHub : ICodeIntelligence
{
    /// <summary>Lo que se espera al LSP antes de contestar con las palabras de Arduino (el editor no se queda esperando).</summary>
    public static readonly TimeSpan LspPatience = TimeSpan.FromSeconds(4);

    private readonly WordIntelligence _words = new();

    /// <summary>El cliente LSP del proyecto que se ve, si ya contestó a <c>initialize</c>; null sin servidor.</summary>
    public LspClient? Lsp { get; set; }

    /// <summary>La tarjeta de la placa del micro que se ve (los pines que se proponen).</summary>
    public McuCard? Card { get; set; }

    private LspClient? Ready => Lsp is { IsReady: true, IsClosed: false } l ? l : null;

    public IReadOnlyCollection<char> CompletionTriggers => Ready?.CompletionTriggers ?? _words.CompletionTriggers;

    public bool CompletionIncomplete => Ready?.CompletionIncomplete ?? false;

    public async Task<IReadOnlyList<CompletionItem>> CompleteAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        IReadOnlyList<CompletionItem> items = await Ask(l => l.CompleteAsync(document, file, position, cancellationToken), null, cancellationToken).ConfigureAwait(false)
            ?? await _words.CompleteAsync(document, file, position, cancellationToken).ConfigureAwait(false);
        if (Card is not { } card) return items;
        string line = document.GetLine(Math.Clamp(position.Line, 0, document.LineCount - 1));
        var pins = BoardPins.Complete(card, line[..Math.Clamp(position.Column, 0, line.Length)]);
        if (pins.Count == 0) return items;
        // Los pines primero; lo del LSP con el mismo nombre (A0, SDA) se quita para no repetirlo.
        var names = pins.Select(p => p.Label).ToHashSet(StringComparer.Ordinal);
        return [.. pins, .. items.Where(i => !names.Contains(i.Label))];
    }

    public async Task<HoverInfo?> HoverAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken) =>
        await Ask(l => l.HoverAsync(document, file, position, cancellationToken), null, cancellationToken).ConfigureAwait(false);

    public async Task<SignatureInfo?> SignatureAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken) =>
        await Ask(l => l.SignatureAsync(document, file, position, cancellationToken), null, cancellationToken).ConfigureAwait(false);

    public async Task<CodeLocation?> DefinitionAsync(CodeDocument document, string file, TextPosition position, CancellationToken cancellationToken) =>
        await Ask(l => l.DefinitionAsync(document, file, position, cancellationToken), null, cancellationToken).ConfigureAwait(false)
        ?? await _words.DefinitionAsync(document, file, position, cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<CodeEdit>> RenameAsync(CodeDocument document, string file, TextPosition position, string newName, CancellationToken cancellationToken)
    {
        var edits = await Ask(l => l.RenameAsync(document, file, position, newName, cancellationToken), null, cancellationToken, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        return edits is { Count: > 0 } ? edits : await _words.RenameAsync(document, file, position, newName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Lo que conteste el LSP en su plazo; si no está, falla o tarda, <paramref name="fallback"/>.</summary>
    private async Task<T?> Ask<T>(Func<LspClient, Task<T>> request, T? fallback, CancellationToken cancellationToken, TimeSpan? patience = null) where T : class?
    {
        if (Ready is not { } lsp) return fallback;
        var task = request(lsp);
        try
        {
            return await task.WaitAsync(patience ?? LspPatience, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return fallback;
        }
        catch (Exception e) when (e is IOException or JsonRpcException)
        {
            return fallback;
        }
    }
}
