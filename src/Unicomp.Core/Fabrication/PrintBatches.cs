// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Numerics;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Fabrication;

/// <summary>Una copia de una pieza en la cama: su nombre («Chasis» o «Remache 11__2»), la malla como se imprime y el rectángulo que ocupa (mm, desde la esquina útil).</summary>
public sealed record BedItem(string Name, string PartId, PartMesh Mesh, double X, double Y, double W, double H, bool Rotated);

/// <summary>
/// Una tanda: una cama llena de piezas del mismo material y del mismo grupo (Print es el de la primera; cada objeto lleva el suyo en el
/// laminador, como en exportar.py), con la matriz de
/// cada objeto para el 3MF (girada 90° si hace falta y centrada en la cama).
/// </summary>
public sealed record PrintBatch(string Name, string MaterialId, PrintSettings Print, IReadOnlyList<BedItem> Items, double OffsetX, double OffsetY)
{
    public Matrix4x4 Transform(BedItem item, PrinterSettings printer)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(printer);
        var rot = item.Rotated ? new Matrix4x4(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1) : Matrix4x4.Identity;
        return rot * Matrix4x4.CreateTranslation((float)(printer.Margin + OffsetX + item.X + item.W / 2), (float)(printer.Margin + OffsetY + item.Y + item.H / 2), 0);
    }
}

/// <summary>
/// Las tandas de impresión (diseno-mecanica.md §6, ronda M2.2), con el acomodo de exportar.py de las monedas: estantes con la pieza más
/// alta primero y giro de 90° (acomodar()), y cada cama llena con todas las que quepan antes de abrir otra (camas()). Cada rectángulo es
/// la huella de la pieza más 1 mm por lado, separado de los vecinos lo que diga la impresora.
/// </summary>
public static class PrintBatches
{
    public static List<PrintBatch> Build(MechanicsModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var printer = model.Printer;
        double width = printer.BedWidth - 2 * printer.Margin, depth = printer.BedDepth - 2 * printer.Margin;
        var batches = new List<PrintBatch>();
        var printed = model.Parts.Where(p => p.Kind is PartKind.Imported or PartKind.Modeled && p.Process == Mechanics.Process.Fdm && model.MeshOf(p) is not null);
        // Una tanda por material y grupo (como las de exportar.py: el laminador lleva los parámetros de cada objeto).
        foreach (var g in printed.GroupBy(p => (p.MaterialId ?? "", p.Group)).OrderBy(g => g.Key.Item2, StringComparer.Ordinal).ThenBy(g => g.Key.Item1, StringComparer.Ordinal))
        {
            var meshes = g.ToDictionary(p => p.Id, p => Fdm.OnBed(model.MeshOf(p)!, p.Print));
            var names = g.ToDictionary(p => p.Id, p => p.Name);
            // Como exportar.py de la maqueta: la separación ya cuenta el brim común de la tanda (el de los bordes cae en el margen de
            // la cama); la pieza con más brim ocupa lo que le sobra por cada lado.
            double brim = g.Min(p => p.Print?.Brim ?? 0), spacing = g.Max(p => p.Print?.Spacing ?? printer.Spacing);
            var rects = g.SelectMany(p => Enumerable.Range(1, p.Quantity).Select(k => (Name: p.Quantity == 1 ? p.Id : $"{p.Id}__{k}", Part: p.Id,
                W: (double)meshes[p.Id].Size.X + 2 + 2 * ((p.Print?.Brim ?? 0) - brim), H: (double)meshes[p.Id].Size.Y + 2 + 2 * ((p.Print?.Brim ?? 0) - brim)))).ToList();
            int n = 1;
            while (rects.Count > 0)
            {
                List<(string Name, string Part, double X, double Y, bool Rotated, double W, double H)>? placed = null;
                for (int k = rects.Count; k > 0 && placed is null; k--) placed = Shelves(rects.Take(k).ToList(), width, depth, spacing);
                if (placed is null) throw new NestingException(rects[0].Part, $"«{names[rects[0].Part]}» no cabe en la cama de la {printer.Name} ni sin otras piezas al lado.");
                double dx = (width - placed.Max(p => p.X + p.W)) / 2, dy = (depth - placed.Max(p => p.Y + p.H)) / 2;
                string label = g.Key.Item2.Length > 0 ? g.Key.Item2 : g.Key.Item1;
                if (batches.Any(b => b.Name == $"{Slug(label)}-{n}")) label += " " + g.Key.Item1;
                batches.Add(new PrintBatch(string.Create(CultureInfo.InvariantCulture, $"{Slug(label)}-{n++}"), g.Key.Item1, g.First().Print ?? PrintSettings.Default,
                    [.. placed.Select(p => new BedItem(names[p.Part] + p.Name[p.Part.Length..], p.Part, meshes[p.Part], p.X, p.Y, p.W, p.H, p.Rotated))], dx, dy));
                var used = placed.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                rects.RemoveAll(r => used.Contains(r.Name));
            }
        }

        return batches;
    }

    /// <summary>«Carro: chasis» → «carro-chasis» (nombre de archivo).</summary>
    public static string Slug(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        // Sin Normalize: el exe AOT corre con la globalización invariante y no descompone las tildes.
        const string accented = "áéíóúüñÁÉÍÓÚÜÑ", plain = "aeiouunAEIOUUN";
        var sb = new System.Text.StringBuilder();
        foreach (char c in text)
        {
            int k = accented.IndexOf(c, StringComparison.Ordinal);
            char ch = k >= 0 ? plain[k] : c;
            sb.Append(char.IsAsciiLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-');
        }

        var s = string.Join('-', sb.ToString().Split('-', StringSplitOptions.RemoveEmptyEntries));
        return s.Length > 0 ? s : "tanda";
    }

    /// <summary>acomodar() de chasis_impreso/exportar.py: null si no caben todas.</summary>
    private static List<(string Name, string Part, double X, double Y, bool Rotated, double W, double H)>? Shelves(
        List<(string Name, string Part, double W, double H)> rects, double width, double depth, double gap)
    {
        var result = new List<(string, string, double, double, bool, double, double)>();
        double x = 0, y = 0, shelf = 0;
        foreach (var r in rects.OrderByDescending(r => Math.Max(r.W, r.H)))
        {
            (double W, double H, bool Rot)[] options = [(r.W, r.H, false), (r.H, r.W, true)];
            (double W, double H, bool Rot)? spot = null;
            foreach (var o in options.OrderBy(o => o.H))
                if (x + o.W <= width && y + o.H <= depth && (shelf == 0 || o.H <= shelf || x == 0)) { spot = o; break; }
            if (spot is null)
            {
                y += shelf + gap;
                x = 0;
                shelf = 0;
                foreach (var o in options.OrderByDescending(o => o.W))
                    if (o.W <= width && y + o.H <= depth) { spot = o; break; }
                if (spot is null) return null;
            }

            var (w, h, rot) = spot.Value;
            result.Add((r.Name, r.Part, x, y, rot, w, h));
            x += w + gap;
            shelf = Math.Max(shelf, h);
        }

        return result;
    }
}
