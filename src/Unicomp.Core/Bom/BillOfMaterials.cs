using System.Globalization;
using System.Text;
using Unicomp.Core.Catalog;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Schematic;

namespace Unicomp.Core.Bom;

public sealed record BomLine(string Name, int Quantity, string Value, IReadOnlyList<string> References);

/// <summary>Cables de un color: cuántos y largo total estimado por sus rutas bezier (0 si alguno no tiene ruta).</summary>
public sealed record BomWireLine(string Color, int Count, float LengthMeters);

public sealed record BomList(IReadOnlyList<BomLine> Components, IReadOnlyList<BomWireLine> Wires);

/// <summary>Lista de materiales desde el Circuit (qué y cuántos) y el Layout3D (cables por color y largo).</summary>
public static class BillOfMaterials
{
    public static BomList Build(Circuit.Circuit circuit, Layout3D.Layout3D layout, ComponentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(circuit);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(catalog);
        var components = circuit.Components
            .Select(c => (c.Reference, Def: catalog.Get(c.DefinitionId), Value: c.Value ?? catalog.Get(c.DefinitionId).Electrical.Value))
            .GroupBy(x => (x.Def.Id, x.Value))
            .OrderBy(g => g.First().Def.Name, StringComparer.Ordinal).ThenBy(g => g.Key.Value)
            .Select(g => new BomLine(g.First().Def.Name, g.Count(), SymbolShapes.ValueText(g.First().Def, g.Key.Value), g.Select(x => x.Reference).ToList()))
            .ToList();
        var wires = layout.Wires
            .GroupBy(w => w.Color ?? "sin color")
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new BomWireLine(g.Key, g.Count(), g.Sum(w => AutoPlace3D.Route(w, circuit, layout, catalog)?.Length ?? 0)))
            .ToList();
        return new BomList(components, wires);
    }

    /// <summary>CSV con punto y coma (lo abre Excel en español sin preguntar); largos en cm.</summary>
    public static string Csv(BomList bom)
    {
        ArgumentNullException.ThrowIfNull(bom);
        var sb = new StringBuilder();
        sb.AppendLine("Componente;Cantidad;Valor;Referencias");
        foreach (var l in bom.Components)
            sb.Append(Cell(l.Name)).Append(';').Append(l.Quantity.ToString(CultureInfo.InvariantCulture)).Append(';').Append(Cell(l.Value)).Append(';').Append(Cell(string.Join(" ", l.References))).AppendLine();
        sb.AppendLine();
        sb.AppendLine("Cable;Cantidad;Largo total (cm)");
        foreach (var w in bom.Wires)
            sb.Append(Cell(w.Color)).Append(';').Append(w.Count.ToString(CultureInfo.InvariantCulture)).Append(';').Append((w.LengthMeters * 100).ToString("0.0", CultureInfo.InvariantCulture)).AppendLine();
        return sb.ToString();
    }

    /// <summary>Tres columnas separadas por tabulador (Componente · Cantidad · Valor; los cables van por color con su largo): pegado en Word o Excel sale como tabla.</summary>
    public static string Tsv(BomList bom)
    {
        ArgumentNullException.ThrowIfNull(bom);
        var sb = new StringBuilder();
        sb.AppendLine("Componente\tCantidad\tValor");
        foreach (var l in bom.Components)
            sb.Append(l.Name).Append('\t').Append(l.Quantity.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(l.Value).AppendLine();
        foreach (var w in bom.Wires)
            sb.Append("Cable ").Append(w.Color).Append('\t').Append(w.Count.ToString(CultureInfo.InvariantCulture)).Append('\t').Append((w.LengthMeters * 100).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',')).Append(" cm").AppendLine();
        return sb.ToString();
    }

    private static string Cell(string text) => text.Contains(';', StringComparison.Ordinal) || text.Contains('"', StringComparison.Ordinal)
        ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
        : text;
}
