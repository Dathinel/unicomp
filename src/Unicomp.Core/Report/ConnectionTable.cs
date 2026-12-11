// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Report;

public sealed record ConnectionRow(string Reference, string From, string To, string Net, string Color,
    float? LengthMeters, Terminal Target, bool IsWire)
{
    public IReadOnlyList<string> Cells => [Reference, From, To, Net, Color,
        LengthMeters is { } length ? (length * 100).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') : "—"];
}

/// <summary>Cables físicos, después patas; cada grupo ordenado por nombre de red y referencia. No cuenta como cable una unión por la tira de la placa.</summary>
public static class ConnectionTable
{
    public static IReadOnlyList<string> Header { get; } = ["Referencia", "Desde", "Hasta", "Red", "Color", "Largo estimado (cm)"];

    public static IReadOnlyList<ConnectionRow> Build(Circuit.Circuit circuit, Layout3D.Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var board = layout.NewBoard();
        var physical = AutoPlace3D.Nets(circuit, layout, catalog);
        var schematic = new SchematicNets(circuit, catalog);
        var identity = new PinIdentity(circuit, catalog);
        var netOf = schematic.Nets.SelectMany(n => n.Pins.Select(p => (Pin: identity.Of(p), n.Id)))
            .GroupBy(x => x.Pin).ToDictionary(g => g.Key, g => g.First().Id);
        string Name(Terminal terminal)
        {
            var pins = terminal.Pin is { } pin ? physical.PinsOf(terminal).Prepend(identity.Of(pin)) : physical.PinsOf(terminal);
            int net = pins.Select(p => netOf.GetValueOrDefault(identity.Of(p))).FirstOrDefault(n => n != 0);
            return net == 0 ? "—" : schematic.NameOf(net);
        }
        string HoleText(Hole hole) => layout.Boards.Count > 1 ? $"Placa {hole.Board + 1} · {hole.Row}{hole.Column}" : hole.ToString();
        string Endpoint(Terminal terminal) => terminal.Pin?.ToString() ?? (terminal.Hole is { } hole ? HoleText(hole) : "—");
        var rows = new List<ConnectionRow>();
        foreach (var wire in layout.Wires)
        {
            rows.Add(new(wire.Id, Endpoint(wire.A), Endpoint(wire.B), Name(wire.A), wire.Color ?? WireColors.Default,
                AutoPlace3D.Route(wire, circuit, layout, catalog)?.Length, wire.A, true));
        }
        foreach (var component in circuit.Components)
        {
            var placement = layout.PlacementOf(component.Reference);
            var holes = placement is null ? [] : AutoPlace3D.PinHoles(board, placement, circuit, catalog)
                .ToDictionary(x => identity.Of(new PinRef(component.Reference, x.Pin)), x => x.Hole);
            foreach (var pin in catalog.Get(component.DefinitionId).Pins)
            {
                var reference = new PinRef(component.Reference, pin.Name);
                string location = holes.TryGetValue(reference, out var hole)
                    ? board?.IsValid(hole) == true ? HoleText(hole) : "sin hueco válido"
                    : placement is null ? "sin colocar" : "suelta en la mesa";
                var terminal = Terminal.Of(reference);
                rows.Add(new(component.Reference, reference.ToString(), location, Name(terminal), "—", null, terminal, false));
            }
        }
        return rows.OrderBy(r => !r.IsWire).ThenBy(r => r.Net, StringComparer.Ordinal)
            .ThenBy(r => r.Reference, StringComparer.Ordinal).ThenBy(r => r.From, StringComparer.Ordinal).ToList();
    }

    public static ReportTable ForReport(IReadOnlyList<ConnectionRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return new(Header, rows.Select(r => r.Cells).ToList());
    }

    public static string Csv(IReadOnlyList<ConnectionRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var text = new StringBuilder();
        text.AppendLine(string.Join(';', Header));
        foreach (var row in rows) text.AppendLine(string.Join(';', row.Cells.Select(MeasurementsCsv.Field)));
        return text.ToString();
    }
}
