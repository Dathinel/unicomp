// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Editor;

/// <summary>Pieza copiada: lo que la define sin su referencia (se asigna al pegar), sus símbolos (uno por canal en un operacional doble) tal como estaban colocados, el cursor del potenciómetro o trimmer, la señal de una fuente y el estímulo del sensor.</summary>
public sealed record ClipboardItem(string DefinitionId, double? Value, string? Notes, int? LegSpan, IReadOnlyList<SymbolPlacement> Symbols,
    double? Cursor = null, double? Stimulus = null, SignalSpec? Signal = null);

/// <summary>Cable copiado entre dos piezas del portapapeles, por su índice.</summary>
public sealed record ClipboardWire(int A, string PinA, int B, string PinB, string? Color);

/// <summary>Lo copiado del esquema (Ctrl+C): piezas y los cables que las unen entre sí; vive en memoria mientras dura la sesión.</summary>
public sealed record SchematicClipboard(IReadOnlyList<ClipboardItem> Items, IReadOnlyList<ClipboardWire> Wires)
{
    /// <summary>Copia las piezas con símbolo y los cables cuyos dos extremos están entre ellas.</summary>
    public static SchematicClipboard From(CircuitViews views, IReadOnlyList<string> references)
    {
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(references);
        var items = new List<ClipboardItem>();
        var index = new Dictionary<string, int>();
        foreach (var r in references)
        {
            var symbols = views.Schematic.Symbols.Where(s => s.Reference == r).ToList();
            if (symbols.Count == 0) continue;
            var c = views.Circuit.Component(r);
            index[r] = items.Count;
            items.Add(new ClipboardItem(c.DefinitionId, c.Value, c.Notes, c.LegSpan, symbols, c.Position, c.Stimulus, c.Signal));
        }
        var wires = views.Circuit.Wires
            .Where(w => index.ContainsKey(w.A.Component) && index.ContainsKey(w.B.Component))
            .Select(w => new ClipboardWire(index[w.A.Component], w.A.Pin, index[w.B.Component], w.B.Pin, w.Color))
            .ToList();
        return new SchematicClipboard(items, wires);
    }
}
