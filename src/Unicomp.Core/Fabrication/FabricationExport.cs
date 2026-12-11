// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Fabrication;

/// <summary>Hojas de láser de un material y espesor: cada hoja con sus piezas ya acomodadas (sin compensar).</summary>
public sealed record LaserBatch(string MaterialId, double Thickness, double Width, double Height, IReadOnlyList<IReadOnlyList<PlacedItem>> Sheets)
{
    public string FilePrefix => $"{MaterialId}-{Thickness.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', '_')}mm";
}

/// <summary>Lo que se escribió y dónde.</summary>
public sealed record ExportedFile(string Path, string Kind);

/// <summary>Exportar a fabricación con algo en rojo: no se escribe nada (D-015, §8). Reasons dice dónde y por qué.</summary>
public sealed class FabricationBlockedException : Exception
{
    public FabricationBlockedException()
    {
    }

    public FabricationBlockedException(string message)
        : base(message)
    {
    }

    public FabricationBlockedException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public FabricationBlockedException(IReadOnlyList<string> reasons)
        : base("No se exporta: " + string.Join("; ", reasons)) => Reasons = reasons;

    public IReadOnlyList<string> Reasons { get; } = [];
}

/// <summary>
/// Salidas de fabricación de la mecánica (diseno-mecanica.md §6): SVG y DXF R12 por hoja de láser (piezas Laser de cada material y
/// espesor, acomodadas en hojas de 600 × 400 con 5 mm de margen y 3 entre piezas, y compensadas por kerf) y plantillas PDF 1:1 de las
/// piezas HandCut, y las piezas FDM: un STL binario por pieza (como va en la cama) y un 3MF por tanda (§6, ronda M2.2). Antes de
/// escribir mira <see cref="Blockers"/>: nada sale con una comprobación en rojo (una malla abierta o que no cabe en la cama lo es).
/// </summary>
public sealed class FabricationExport(MechanicsModel model, MaterialLibrary materials, CommercialLibrary commercials)
{
    public double SheetWidth { get; init; } = 600;
    public double SheetHeight { get; init; } = 400;
    public string Title { get; init; } = "Mecánica";

    /// <summary>
    /// El resultado al día de cada instancia modelada (<c>PartSession.ResultOf</c>), o null si falta regenerarla. Sin él, una
    /// pieza modelada bloquea: no se sabe si su árbol está en rojo.
    /// </summary>
    public Func<MechPart, Cad.PartResult?>? Modeled { get; init; }

    /// <summary>
    /// La última comprobación de interferencias de este mismo montaje (C4.4), o null si no se hizo o cambió algo. Con más de una
    /// pieza, <see cref="Write"/> no exporta sin ella (D-015: nada sale sin comprobar, sin forma de saltarlo); la pestaña la hace antes.
    /// </summary>
    public InterferenceReport? Interference { get; init; }

    /// <summary>Las de nivel 1 y las del ensamblaje: relaciones que no se cumplen y choques.</summary>
    public List<CheckResult> Checks() =>
        [.. new StrengthChecks(model, materials, commercials).Run(), .. Mechanics.AssemblyChecks.From(model, model.Mates.Count > 0 ? AssemblySolver.Solve(model) : null, Interference)];

    /// <summary>
    /// Las razones que impiden exportar: comprobaciones en rojo (las de <paramref name="checks"/> si ya se corrieron), piezas modeladas
    /// con operaciones en rojo o en ámbar (o sin regenerar), piezas que no caben en la hoja o en la cama y, si no se dan las
    /// comprobaciones hechas, que falten las interferencias.
    /// </summary>
    public List<string> Blockers(IReadOnlyList<CheckResult>? checks = null)
    {
        var reasons = (checks ?? Checks()).Where(c => c.Blocks).Select(c => c.Summary).ToList();
        if (checks is null && Interference is null && model.Parts.Count > 1)
            reasons.Add("Faltan las interferencias de este montaje: Fabricar las comprueba antes de exportar (o pulse I).");
        foreach (var p in model.Parts.Where(p => p.Kind == PartKind.Modeled))
        {
            if (Modeled?.Invoke(p) is not { } r) reasons.Add($"«{p.Name}» aún no está regenerada: espere a que termine.");
            else if (r.Features.FirstOrDefault(f => f.Status is Cad.FeatureStatus.Error or Cad.FeatureStatus.Warning) is { } f)
                reasons.Add($"«{p.Name}»: la operación «{model.FindDefinition(p.DefinitionId)?.Find(f.FeatureId)?.Name ?? f.FeatureId}» está en {(f.Status == Cad.FeatureStatus.Error ? "rojo" : "ámbar")}" + (f.Message is { } m ? $" ({m})" : "") + ". Arréglela en su árbol (F4).");
            else reasons.AddRange(r.Flats.SelectMany(x => x.Issues));
        }
        // Cada acomodo por su lado: que no quepa el láser no esconde que tampoco quepa una tanda de impresión.
        foreach (Action nest in (ReadOnlySpan<Action>)[() => LaserBatches(), () => TemplateItems(), () => PrintBatches.Build(model)])
        {
            try
            {
                nest();
            }
            catch (NestingException ex)
            {
                reasons.Add(ex.Message);
            }
        }

        return reasons;
    }

    public List<LaserBatch> LaserBatches() =>
        [.. model.Parts.Where(p => p.Process == Mechanics.Process.Laser && (p.Kind == PartKind.Sheet && p.Profile is not null || Flats(p).Count > 0))
            .GroupBy(p => (p.MaterialId ?? "", p.NominalThickness))
            .OrderBy(g => g.Key.Item1, StringComparer.Ordinal).ThenBy(g => g.Key.NominalThickness)
            .Select(g => new LaserBatch(g.Key.Item1, g.Key.NominalThickness, SheetWidth, SheetHeight,
                [.. Nesting.Pack([.. g.SelectMany(Copies)], SheetWidth - 10, SheetHeight - 10, 3, 0).Select(s => (IReadOnlyList<PlacedItem>)s)]))];

    /// <summary>Los desarrollos de una pieza modelada de lámina o chapa (diseno-cad.md §5), o ninguno.</summary>
    private IReadOnlyList<Cad.SheetFlat> Flats(MechPart p) => p.Kind == PartKind.Modeled && Modeled?.Invoke(p) is { } r ? r.Flats : [];

    /// <summary>La hoja lista para el láser: piezas a 5 mm del borde y compensadas por kerf.</summary>
    public Drawing2D LaserSheet(IReadOnlyList<PlacedItem> sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var d = new Drawing2D();
        foreach (var p in sheet)
        {
            var (min, _) = p.Drawing.Bounds();
            d.Add(KerfOffset.Compensate(p.Drawing.Placed(min.X + 5, min.Y + 5, false), model.Kerf));
        }

        return d;
    }

    /// <summary>Piezas HandCut para las plantillas, con su rótulo «Nombre ×cantidad – nota».</summary>
    public List<NestItem> TemplateItems() =>
        [.. model.Parts.Where(p => p.Kind == PartKind.Sheet && p.Process == Mechanics.Process.HandCut && p.Profile is not null)
            .Select(p => new NestItem(p.Name, p.Profile!.Evaluate(StrengthChecks.Variables(model, p)), Label(p))),
         .. model.Parts.Where(p => p.Process == Mechanics.Process.HandCut).SelectMany(p => Flats(p).Select(f => new NestItem(f.Name, f.Drawing, $"{f.Name} ×{p.Quantity.ToString(CultureInfo.InvariantCulture)}")))];

    private static string Label(MechPart p) => $"{p.Name} ×{p.Quantity.ToString(CultureInfo.InvariantCulture)}" + (p.Notes.Length > 0 ? $" – {p.Notes}" : "");

    private IEnumerable<NestItem> Copies(MechPart p)
    {
        if (p.Kind == PartKind.Modeled)
            return Enumerable.Range(0, p.Quantity).SelectMany(_ => Flats(p).Select(f => new NestItem(f.Name, f.Drawing, f.Name)));
        var d = p.Profile!.Evaluate(StrengthChecks.Variables(model, p));
        return Enumerable.Range(0, p.Quantity).Select(_ => new NestItem(p.Name, d, p.Name));
    }

    /// <summary>Escribe todo en la carpeta (laser\*.svg, laser\*.dxf y plantillas.pdf) o lanza <see cref="FabricationBlockedException"/> sin escribir nada.</summary>
    public List<ExportedFile> Write(string folder)
    {
        var reasons = Blockers();
        if (reasons.Count > 0) throw new FabricationBlockedException(reasons);
        var files = new List<ExportedFile>();
        string laser = Path.Combine(folder, "laser");
        foreach (var batch in LaserBatches())
        {
            var mat = materials.With(model.Materials).Find(batch.MaterialId)?.Name ?? batch.MaterialId;
            for (int i = 0; i < batch.Sheets.Count; i++)
            {
                Directory.CreateDirectory(laser);
                var sheet = LaserSheet(batch.Sheets[i]);
                string name = $"{batch.FilePrefix}-hoja-{i + 1}";
                string comment = string.Create(CultureInfo.InvariantCulture, $"{Title}: {mat} de {batch.Thickness:0.##} mm, hoja {i + 1}/{batch.Sheets.Count} de {batch.Width:0} x {batch.Height:0} mm; kerf compensado = {model.Kerf:0.###} mm; rojo = cortar (0,1 mm), negro = grabar, azul = doblar");
                File.WriteAllText(Path.Combine(laser, name + ".svg"), LaserSvgWriter.Write(sheet, batch.Width, batch.Height, comment));
                File.WriteAllText(Path.Combine(laser, name + ".dxf"), DxfWriter.Write(sheet, $"mm; {mat} {batch.Thickness:0.##} mm; kerf {model.Kerf:0.###}"));
                files.Add(new ExportedFile(Path.Combine(laser, name + ".svg"), "SVG láser"));
                files.Add(new ExportedFile(Path.Combine(laser, name + ".dxf"), "DXF R12"));
            }
        }

        var batches = PrintBatches.Build(model);
        if (batches.Count > 0)
        {
            string fdm = Path.Combine(folder, "impresion"), stl = Path.Combine(fdm, "stl");
            Directory.CreateDirectory(stl);
            var lib = materials.With(model.Materials);
            // Dos piezas con el mismo nombre (o el mismo nombre de archivo) no se pisan: la segunda lleva su id.
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in model.Parts.Where(p => p.Kind is PartKind.Imported or PartKind.Modeled && p.Process == Mechanics.Process.Fdm && model.MeshOf(p) is not null))
            {
                string name = PrintBatches.Slug(p.Name);
                if (!taken.Add(name))
                {
                    name += "-" + PrintBatches.Slug(p.Id);
                    for (int k = 2; !taken.Add(name); k++) name = string.Create(CultureInfo.InvariantCulture, $"{PrintBatches.Slug(p.Name)}-{PrintBatches.Slug(p.Id)}-{k}");
                }
                string file = Path.Combine(stl, name + ".stl");
                File.WriteAllBytes(file, Fdm.OnBed(model.MeshOf(p)!, p.Print).ToStl($"Unicomp {p.Name} x{p.Quantity}"));
                files.Add(new ExportedFile(file, "STL binario"));
            }

            foreach (var b in batches)
            {
                string file = Path.Combine(fdm, b.Name + ".3mf");
                string mat = lib.Find(b.MaterialId)?.Name ?? b.MaterialId;
                using (var fs = File.Create(file))
                    ThreeMf.Write(fs, [.. b.Items.Select(i => new ThreeMfObject(i.Name, i.Mesh, b.Transform(i, model.Printer), mat)
                    {
                        Color = MechanicsMesh.HexOf(b.MaterialId),
                        Print = model.Parts.Find(p => p.Id == i.PartId)?.Print ?? b.Print,
                    })], $"{Title}: {b.Name}");
                files.Add(new ExportedFile(file, "3MF por tanda"));
            }
        }

        var items = TemplateItems();
        if (items.Count > 0)
        {
            Directory.CreateDirectory(folder);
            string pdf = Path.Combine(folder, "plantillas.pdf");
            File.WriteAllBytes(pdf, TemplatePdf.Write(Title, items));
            files.Add(new ExportedFile(pdf, "Plantillas PDF 1:1"));
        }

        return files;
    }
}
