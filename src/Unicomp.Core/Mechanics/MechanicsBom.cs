// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Mechanics;

/// <summary>Línea de la lista de materiales de la mecánica: qué, cuántos, detalle de compra y masa total en g (null = sin dato).</summary>
public sealed record MechBomLine(string Group, string Name, int Quantity, string Detail, double? MassGrams);

/// <summary>
/// Lista de materiales de la mecánica (diseno-mecanica.md §8): láminas por material y espesor (área neta y cuántas hojas de láser, o el
/// área para cortar a mano), perfiles por largo y comerciales por referencia; masa por pieza y del conjunto.
/// </summary>
public static class MechanicsBom
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    public static List<MechBomLine> Build(MechanicsModel model, MaterialLibrary materials, CommercialLibrary commercials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(commercials);
        var lib = materials.With(model.Materials);
        var lines = new List<MechBomLine>();
        var laser = new FabricationExport(model, materials, commercials).LaserBatches().ToDictionary(b => (b.MaterialId, b.Thickness), b => b.Sheets.Count);
        foreach (var g in model.Parts.Where(p => p.Kind == PartKind.Sheet && p.MaterialId is not null && p.Profile is not null)
                     .GroupBy(p => (p.MaterialId!, p.NominalThickness, p.Process)).OrderBy(g => g.Key.Item1, StringComparer.Ordinal))
        {
            var mat = lib.Find(g.Key.Item1);
            double area = g.Sum(p => NetArea(model, p) * p.Quantity);
            double? mass = mat is null ? null : g.Sum(p => UnitMass(model, p, lib, commercials) * p.Quantity);
            string buy = g.Key.Process == Process.Laser && laser.TryGetValue((g.Key.Item1, g.Key.NominalThickness), out int n)
                ? string.Create(Es, $"{n} hoja{(n == 1 ? "" : "s")} de 600 × 400 para láser; {area / 1e6:0.###} m² de piezas")
                : string.Create(Es, $"{area / 1e6:0.###} m² de piezas para cortar a mano");
            lines.Add(new MechBomLine("Láminas", string.Create(Es, $"{mat?.Name ?? g.Key.Item1} de {g.Key.NominalThickness:0.##} mm"), g.Sum(p => p.Quantity), buy, mass));
        }

        foreach (var g in model.Parts.Where(p => p.Kind == PartKind.Stock).GroupBy(p => p.DefinitionId ?? p.Name).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = g.First();
            var prof = commercials.Profiles.FirstOrDefault(x => x.Id == first.DefinitionId);
            double? mass = g.All(p => MaterialOf(p, lib, commercials) is null) ? null : g.Sum(p => UnitMass(model, p, lib, commercials) * p.Quantity);
            string lengths = string.Join(", ", g.Select(p => string.Create(Es, $"{p.Quantity} × {p.Length:0} mm")));
            lines.Add(new MechBomLine("Perfiles", prof?.Name ?? first.Name, g.Sum(p => p.Quantity), lengths + string.Create(Es, $" ({g.Sum(p => p.Length * p.Quantity):0} mm en total)"), mass));
        }

        foreach (var g in model.Parts.Where(p => p.Kind == PartKind.Commercial && p.DefinitionId is not null).GroupBy(p => p.DefinitionId!).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            int qty = g.Sum(p => p.Quantity);
            double? each = CommercialMass(commercials, g.Key);
            lines.Add(new MechBomLine("Comerciales", Designation(commercials, g.Key), qty, g.Key, each * qty));
        }

        // Las modeladas entran con la teselación de su instancia (C7); sin ella (sin regenerar) no cuentan todavía.
        foreach (var p in model.Parts.Where(p => p.Kind is PartKind.Imported or PartKind.Modeled).OrderBy(p => p.Group, StringComparer.Ordinal).ThenBy(p => p.Name, StringComparer.Ordinal))
        {
            var mat = lib.Find(p.MaterialId ?? "");
            var print = p.Print ?? PrintSettings.Default;
            if (Printed(model, p, lib) is { } est)
                lines.Add(new MechBomLine("Piezas impresas", p.Name, p.Quantity,
                    string.Create(Es, $"{mat?.Name.Split(' ')[0] ?? p.MaterialId}, capa {print.LayerHeight:0.##}, {print.Perimeters} perímetros, {print.Infill:0} %: {est.Grams:0.#} g y {est.Minutes:0} min c/u{(p.Group.Length > 0 ? $" ({p.Group})" : "")}"),
                    est.Grams * p.Quantity));
            else if (model.MeshOf(p) is not null)
                lines.Add(new MechBomLine("Piezas importadas", p.Name, p.Quantity, p.Notes, UnitMass(model, p, lib, commercials) * p.Quantity));
        }

        // Ferretería y consumibles sin tabla (bridas, cinta PTFE, espuma…): cantidad y nota tal cual.
        foreach (var p in model.Parts.Where(p => p.Kind == PartKind.Commercial && p.DefinitionId is null))
            lines.Add(new MechBomLine("Ferretería y consumibles", p.Name, p.Quantity, p.Notes, null));

        foreach (var p in model.Parts.Where(p => p.Process == Process.Bought && p.Kind == PartKind.Sheet))
            lines.Add(new MechBomLine("Objetos de uso", p.Name, p.Quantity, p.Notes, null));
        return lines;
    }

    public static double? TotalMass(IEnumerable<MechBomLine> lines) => lines.Where(l => l.MassGrams is not null).Sum(l => l.MassGrams);

    /// <summary>Masa y tiempo de una pieza impresa (null si no se imprime o le falta la malla o el material).</summary>
    public static PrintEstimate? Printed(MechanicsModel model, MechPart part, MaterialLibrary materials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(materials);
        if (part.Process != Process.Fdm || model.MeshOf(part) is not { } mesh || materials.Find(part.MaterialId ?? "") is not { } mat) return null;
        var print = part.Print ?? PrintSettings.Default;
        return Fdm.Estimate(Fdm.OnBed(mesh, print), print, mat.Density, model.Printer);
    }

    /// <summary>Lo impreso en total: gramos y horas (con las cantidades), y bobinas de 1 kg con un 10 % de desperdicio (material.md de las monedas).</summary>
    public static (double Grams, double Hours, int Spools) PrintTotals(MechanicsModel model, MaterialLibrary materials)
    {
        ArgumentNullException.ThrowIfNull(model);
        var lib = materials.With(model.Materials);
        double g = 0, min = 0;
        foreach (var p in model.Parts)
            if (Printed(model, p, lib) is { } e)
            {
                g += e.Grams * p.Quantity;
                min += e.Minutes * p.Quantity;
            }

        return (g, min / 60, (int)Math.Ceiling(g * 1.1 / 1000));
    }

    /// <summary>Área neta (exteriores menos agujeros) del perfil en mm².</summary>
    public static double NetArea(MechanicsModel model, MechPart part)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (part.Profile is not { } profile) return 0;
        var d = profile.Evaluate(StrengthChecks.Variables(model, part));
        return SheetImport.Group(d, 0).Sum(p => p.Area);
    }

    /// <summary>El material de una pieza fabricada: el suyo o, en un perfil de la biblioteca sin material propio, el del perfil.</summary>
    public static Material? MaterialOf(MechPart part, MaterialLibrary materials, CommercialLibrary commercials)
    {
        ArgumentNullException.ThrowIfNull(part);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(commercials);
        return materials.Find(part.MaterialId ?? (part.Kind == PartKind.Stock ? commercials.Profiles.FirstOrDefault(x => x.Id == part.DefinitionId)?.MaterialId : null) ?? "");
    }

    /// <summary>
    /// Masa de una unidad de la pieza en g (null sin material o sin geometría): la de esta lista, la del cajetín del plano y la de la
    /// lista de piezas del conjunto (una sola verdad, D-001). Una Modeled se pesa con la teselación de su instancia (<c>ModeledMeshes</c>).
    /// </summary>
    public static double? UnitMass(MechanicsModel model, MechPart part, MaterialLibrary materials, CommercialLibrary commercials)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(part);
        if (part.Kind == PartKind.Commercial) return part.DefinitionId is { } id ? CommercialMass(commercials, id) : null;
        if (MaterialOf(part, materials, commercials) is not { } mat) return null;
        switch (part.Kind)
        {
            case PartKind.Sheet when part.Profile is not null:
                return NetArea(model, part) * StrengthChecks.RealThickness(model, part) * mat.Density * 1e-6;
            case PartKind.Stock when commercials.Profiles.FirstOrDefault(x => x.Id == part.DefinitionId) is var prof && (part.Section is not null || prof is not null):
                return StockArea(part, prof) * part.Length * mat.Density * 1e-6;
            case PartKind.Imported or PartKind.Modeled when model.MeshOf(part) is { } mesh:
                return Printed(model, part, materials)?.Grams ?? Math.Abs(mesh.Volume) * mat.Density * 1e-6;
            default:
                return null;
        }
    }

    private static double StockArea(MechPart p, StockProfile? prof) =>
        p.Section is { } s ? SectionProperties.Of(s).A : prof is null ? 0 : prof.Shape == ProfileShape.Rod ? SectionProperties.Rod(prof.Outer).A : SectionProperties.Tube(prof.Outer, prof.Wall).A;

    /// <summary>Masa de un comercial en g: la de la tabla (rodamientos e imanes) o la del volumen en acero (tornillería).</summary>
    public static double? CommercialMass(CommercialLibrary c, string id)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(id);
        if (c.Bearings.FirstOrDefault(b => b.Designation == id) is { } b) return b.MassGrams;
        if (c.Magnets.Discs.FirstOrDefault(d => d.Designation == id) is { } d) return d.MassGrams;
        if (c.Items.FirstOrDefault(i => i.Id == id) is { } item) return item.MassGrams;
        const double steel = 7.85e-3, brass = 8.5e-3; // g/mm³
        if (c.Standoffs?.Sizes.FirstOrDefault(s => s.Designation == id) is { } so && c.Threads.Rows.FirstOrDefault(r => r.Size == so.Size) is { } th)
            return ((HexArea(so.Key) - Math.PI / 4 * th.D * th.D) * so.Length + (so.Male ? Math.PI / 4 * th.D * th.D * so.MaleLength : 0)) * brass;
        var parts = id.Split('-');
        if (parts.Length < 2) return null;
        string code = parts[0], size = parts[1].Split('x')[0];
        var thread = c.Threads.Rows.FirstOrDefault(r => r.Size == size);
        if (thread is null) return null;
        if (code == CommercialLibrary.Code(c.Nuts.Standard) && c.Nuts.Sizes.FirstOrDefault(n => n.Size == size) is { } nut)
            return (HexArea(nut.Key) - Math.PI / 4 * thread.D * thread.D) * nut.Height * steel;
        if (c.LockNuts is { } ln && code == CommercialLibrary.Code(ln.Standard) && ln.Sizes.FirstOrDefault(n => n.Size == size) is { } lockNut)
            return (HexArea(lockNut.Key) - Math.PI / 4 * thread.D * thread.D) * lockNut.Height * steel * 0.9;
        if (code == CommercialLibrary.Code(c.Washers.Standard) && c.Washers.Sizes.FirstOrDefault(w => w.Size == size) is { } w)
            return Math.PI / 4 * (w.Outer * w.Outer - w.Inner * w.Inner) * w.Thickness * steel;
        var series = c.Bolts.FirstOrDefault(s => CommercialLibrary.Code(s.Standard) == code);
        if (series?.Sizes.FirstOrDefault(s => s.Size == size) is not { } bolt || parts[1].Split('x').Length < 2) return null;
        double length = double.Parse(parts[1].Split('x')[1], CultureInfo.InvariantCulture);
        double head = series.Head switch
        {
            BoltHead.Hex => HexArea(bolt.Key),
            BoltHead.SetScrew => 0,
            _ => Math.PI / 4 * Math.Pow(bolt.HeadDiameter ?? bolt.Key, 2),
        };
        return (head * bolt.HeadHeight + Math.PI / 4 * thread.D * thread.D * length) * steel;
    }

    private static double HexArea(double key) => Math.Sqrt(3) / 2 * key * key;

    /// <summary>
    /// Lo que va en «Material o norma» de la lista de piezas (ISO 7573) para un comercial: la norma de la tornillería con su ISO
    /// («DIN 933 / ISO 4017»), la de las medidas del rodamiento (ISO 15), el material del imán («NdFeB N42») o el de un artículo o perfil.
    /// </summary>
    public static string Standard(CommercialLibrary c, MaterialLibrary materials, string id)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(materials);
        ArgumentNullException.ThrowIfNull(id);
        string Material(string materialId) => materials.Find(materialId)?.Name ?? materialId;
        static string Norm(string standard, string equivalent) => equivalent.Length > 0 ? $"{standard} / {equivalent}" : standard;
        if (c.Bearings.Any(b => b.Designation == id)) return "ISO 15";
        if (c.Magnets.Discs.FirstOrDefault(d => d.Designation == id) is { } m) return $"NdFeB {m.Grade}";
        if (c.Items.FirstOrDefault(i => i.Id == id) is { } item) return Material(item.MaterialId);
        if (c.Profiles.FirstOrDefault(p => p.Id == id) is { } profile) return Material(profile.MaterialId);
        if (c.Standoffs is { } so && so.Sizes.Any(s => s.Designation == id)) return Material(so.MaterialId);
        string code = id.Split('-')[0];
        if (code == CommercialLibrary.Code(c.Nuts.Standard)) return Norm(c.Nuts.Standard, c.Nuts.Equivalent);
        if (code == CommercialLibrary.Code(c.Washers.Standard)) return Norm(c.Washers.Standard, c.Washers.Equivalent);
        if (c.LockNuts is { } ln && code == CommercialLibrary.Code(ln.Standard)) return Norm(ln.Standard, ln.Equivalent);
        return c.Bolts.FirstOrDefault(s => CommercialLibrary.Code(s.Standard) == code) is { } series ? Norm(series.Standard, series.Equivalent) : "";
    }

    /// <summary>Designación de compra: «Tornillo DIN 933 M8 × 60, 8.8», «Tuerca DIN 934 M8», «Rodamiento 608-2Z»…</summary>
    public static string Designation(CommercialLibrary c, string id)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(id);
        if (c.Bearings.Any(b => b.Designation == id)) return $"Rodamiento rígido de bolas {id}";
        if (c.Magnets.Discs.FirstOrDefault(d => d.Designation == id) is { } m) return string.Create(Es, $"Imán de neodimio Ø {m.Diameter:0} × {m.Height:0} {m.Grade} ({id})");
        if (c.Items.FirstOrDefault(i => i.Id == id) is { } item) return item.Name;
        if (c.Standoffs?.Sizes.FirstOrDefault(s => s.Designation == id) is { } so)
            return string.Create(Es, $"Separador hexagonal de latón {so.Size} × {so.Length:0}, {(so.Male ? "macho-hembra" : "hembra-hembra")}");
        var parts = id.Split('-');
        if (parts.Length < 2) return id;
        string code = parts[0], size = parts[1];
        if (code == CommercialLibrary.Code(c.Nuts.Standard)) return $"Tuerca {c.Nuts.Standard} {size}";
        if (code == CommercialLibrary.Code(c.Washers.Standard)) return $"Arandela {c.Washers.Standard} {size}";
        if (c.LockNuts is { } ln && code == CommercialLibrary.Code(ln.Standard)) return $"Tuerca autoblocante {ln.Standard} {size}";
        if (c.Bolts.FirstOrDefault(s => CommercialLibrary.Code(s.Standard) == code) is { } series)
            return $"{(series.Head == BoltHead.SetScrew ? "Prisionero" : "Tornillo")} {series.Standard} {size.Replace("x", " × ", StringComparison.Ordinal)}, {series.MaterialId.Replace("acero-", "", StringComparison.Ordinal)}";
        return id;
    }

    /// <summary>CSV con punto y coma, como la lista de la electrónica.</summary>
    public static string Csv(IEnumerable<MechBomLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var sb = new StringBuilder("Grupo;Pieza;Cantidad;Detalle;Masa (g)\n");
        foreach (var l in lines)
            sb.Append(Serialization.MeasurementsCsv.Field(l.Group)).Append(';').Append(Serialization.MeasurementsCsv.Field(l.Name)).Append(';').Append(l.Quantity.ToString(CultureInfo.InvariantCulture))
              .Append(';').Append(Serialization.MeasurementsCsv.Field(l.Detail)).Append(';').Append(l.MassGrams?.ToString("0.#", Es) ?? "").Append('\n');
        return sb.ToString();
    }
}
