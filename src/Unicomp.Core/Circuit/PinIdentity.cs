// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.Core.Circuit;

/// <summary>Identidad de un pin: «D1.anodo» y «D1.A» son el mismo. Es la única traducción de nombre o alias al nombre del catálogo; la usan las redes físicas (NetBuilder), el extremo libre de un cable (AutoPlace3D.FreeTerminal) y los nodos del Circuit (CircuitNodes).</summary>
public sealed class PinIdentity
{
    private readonly Dictionary<string, ComponentDefinition> _definitions = new(StringComparer.Ordinal);

    public PinIdentity(Circuit circuit, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(catalog);
        foreach (var c in circuit.Components)
            if (catalog.Find(c.DefinitionId) is { } def) _definitions[c.Reference] = def;
    }

    /// <summary>El pin con su nombre de catálogo; tal cual si la pieza o el pin no existen.</summary>
    public PinRef Of(PinRef pin) =>
        _definitions.TryGetValue(pin.Component, out var def) && def.Pins.FirstOrDefault(p => p.Matches(pin.Pin)) is { } p ? pin with { Pin = p.Name } : pin;
}
