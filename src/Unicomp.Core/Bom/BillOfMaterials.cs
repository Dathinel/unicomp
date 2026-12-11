// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Report;
using Unicomp.Core.Catalog;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Schematic;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Bom;

public sealed record BomLine(string Name, int Quantity, string Value, IReadOnlyList<string> References);

/// <summary>Cables de un color: cuántos y largo total estimado por sus rutas bezier (0 si alguno no tiene ruta).</summary>
public sealed record BomWireLine(string Color, int Count, float LengthMeters);

/// <summary>Boards: una línea por tipo de protoboard del montaje (sin referencias); <see cref="Lines"/> es lo que se compra pieza a pieza, componentes y placas.</summary>
public sealed record BomList(IReadOnlyList<BomLine> Components, IReadOnlyList<BomWireLine> Wires)
{
    public IReadOnlyList<BomLine> Boards { get; init; } = [];

    public IEnumerable<BomLine> Lines => Components.Concat(Boards);
}

/// <summary>Lista de materiales desde el Circuit (qué y cuántos) y el Layout3D (protoboards por tipo y cables por color y largo).</summary>
public static class BillOfMaterials
{
    public static BomList Build(Circuit.Circuit circuit, Layout3D.Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var components = circuit.Components
            .Select(c => (c.Reference, Def: catalog.Get(c.DefinitionId), Value: c.Value ?? catalog.Get(c.DefinitionId).Electrical.Value, c.Signal))
            .GroupBy(x => (x.Def.Id, x.Value, x.Signal))
            .OrderBy(g => g.First().Def.Name, StringComparer.Ordinal).ThenBy(g => g.Key.Value)
            .Select(g => new BomLine(g.First().Def.Name, g.Count(), g.Key.Signal?.Label() ?? SymbolShapes.ValueText(g.First().Def, g.Key.Value), g.Select(x => x.Reference).ToList()))
            .ToList();
        var wires = layout.Wires
            .GroupBy(w => w.Color ?? "sin color")
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new BomWireLine(g.Key, g.Count(), g.Sum(w => AutoPlace3D.Route(w, circuit, layout, catalog)?.Length ?? 0)))
            .ToList();
        var boards = layout.Boards
            .GroupBy(b => b.Kind)
            .OrderBy(g => g.Key)
            .Select(g => new BomLine(catalog.Find(g.Key == Nets.BreadboardKind.Points830 ? "Protoboard_830" : "Protoboard_400")?.Name ?? (g.Key == Nets.BreadboardKind.Points830 ? "Protoboard 830" : "Protoboard 400"), g.Count(), "", []))
            .ToList();
        return new BomList(components, wires) { Boards = boards };
    }

    public static ReportTable ForReport(BomList bom)
    {
        ArgumentNullException.ThrowIfNull(bom);
        var rows = new List<IReadOnlyList<string>>();
        foreach (var line in bom.Lines)
        {
            rows.Add([line.Name, line.Quantity.ToString(CultureInfo.InvariantCulture), line.Value, string.Join(" ", line.References)]);
        }

        foreach (var wire in bom.Wires)
        {
            rows.Add([$"Cable {wire.Color}", wire.Count.ToString(CultureInfo.InvariantCulture), $"{wire.LengthMeters * 100:0.0} cm", ""]);
        }

        return new ReportTable(["Componente", "Cantidad", "Valor", "Referencias"], rows);
    }

    /// <summary>CSV con punto y coma (lo abre Excel en español sin preguntar); largos en cm.</summary>
    public static string Csv(BomList bom)
    {
        ArgumentNullException.ThrowIfNull(bom);
        var sb = new StringBuilder();
        sb.AppendLine("Componente;Cantidad;Valor;Referencias");
        foreach (var l in bom.Lines)
            sb.Append(MeasurementsCsv.Field(l.Name)).Append(';').Append(l.Quantity.ToString(CultureInfo.InvariantCulture)).Append(';').Append(MeasurementsCsv.Field(l.Value)).Append(';').Append(MeasurementsCsv.Field(string.Join(" ", l.References))).AppendLine();
        sb.AppendLine();
        sb.AppendLine("Cable;Cantidad;Largo total (cm)");
        foreach (var w in bom.Wires)
            sb.Append(MeasurementsCsv.Field(w.Color)).Append(';').Append(w.Count.ToString(CultureInfo.InvariantCulture)).Append(';').Append((w.LengthMeters * 100).ToString("0.0", CultureInfo.InvariantCulture)).AppendLine();
        return sb.ToString();
    }

    /// <summary>Tres columnas separadas por tabulador (Componente · Cantidad · Valor; los cables van por color con su largo): pegado en Word o Excel sale como tabla.</summary>
    public static string Tsv(BomList bom)
    {
        ArgumentNullException.ThrowIfNull(bom);
        var sb = new StringBuilder();
        sb.AppendLine("Componente\tCantidad\tValor");
        foreach (var l in bom.Lines)
            sb.Append(l.Name).Append('\t').Append(l.Quantity.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(l.Value).AppendLine();
        foreach (var w in bom.Wires)
            sb.Append("Cable ").Append(w.Color).Append('\t').Append(w.Count.ToString(CultureInfo.InvariantCulture)).Append('\t').Append((w.LengthMeters * 100).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')).Append(" cm").AppendLine();
        return sb.ToString();
    }
}
