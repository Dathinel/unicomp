// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Fabrication;

/// <summary>Una pieza para acomodar: su dibujo (en su marco), el rótulo y un ancho mínimo para que el rótulo quepa.</summary>
public sealed record NestItem(string Name, Drawing2D Drawing, string Label = "", double MinWidth = 0);

/// <summary>Pieza ya puesta en una hoja: el dibujo en coordenadas de la hoja (mm, y hacia arriba), si se giró y la esquina de abajo a la izquierda, bajo la que va el rótulo.</summary>
public sealed record PlacedItem(NestItem Item, Drawing2D Drawing, bool Rotated, Pt LabelAt);

/// <summary>
/// Acomodo en estantes, la más alta primero (como empacar() de mecanica.py, §6): estantes de arriba abajo y, dentro de cada uno,
/// columnas donde se apilan las piezas bajas. No busca el óptimo. Una pieza que no cabe ni girada lanza <see cref="NestingException"/>.
/// </summary>
public static class Nesting
{
    /// <param name="items">Las piezas.</param>
    /// <param name="width">Ancho útil de la hoja.</param>
    /// <param name="height">Alto útil.</param>
    /// <param name="gap">Separación entre piezas.</param>
    /// <param name="labelHeight">Alto que se reserva arriba de cada pieza para su rótulo (0 en el láser).</param>
    public static List<List<PlacedItem>> Pack(IReadOnlyList<NestItem> items, double width, double height, double gap, double labelHeight)
    {
        ArgumentNullException.ThrowIfNull(items);
        var sized = new List<(NestItem Item, double W, double H, bool Rotate)>();
        foreach (var it in items)
        {
            var (min, max) = it.Drawing.Bounds();
            double w = max.X - min.X, h = max.Y - min.Y;
            bool rotate = h > w + 1 && h <= width && w + labelHeight <= height;
            if (w > width || h + labelHeight > height) rotate = true;
            if (rotate) (w, h) = (h, w);
            if (w > width + 1e-9 || h + labelHeight > height + 1e-9)
                throw new NestingException(it.Name, $"«{it.Name}» no cabe en la hoja ({w:0} × {h:0} mm en {width:0} × {height:0}).");
            sized.Add((it, Math.Max(w, Math.Min(width, it.MinWidth)), h + labelHeight, rotate));
        }

        // Orden estable: más alta primero y, a igual alto, más ancha (como mecanica.py).
        var order = sized.Select((s, i) => (s, i)).OrderBy(x => -x.s.H).ThenBy(x => -x.s.W).ThenBy(x => x.i).Select(x => x.s).ToList();
        var sheets = new List<Sheet>();
        foreach (var (item, w, h, rotate) in order)
        {
            bool placed = false;
            foreach (var sheet in sheets.Append(null))
            {
                var s = sheet ?? new Sheet();
                if (sheet is null) sheets.Add(s);
                foreach (var shelf in s.Shelves)
                {
                    foreach (var col in shelf.Columns)
                    {
                        if (w <= col.Width + 1e-9 && col.Used + h <= shelf.Height + 1e-9)
                        {
                            Put(s, item, col.X, shelf.Y + col.Used, h, rotate, height, labelHeight);
                            col.Used += h + gap;
                            placed = true;
                            break;
                        }
                    }

                    if (!placed && shelf.X + w <= width && h <= shelf.Height + 1e-9)
                    {
                        shelf.Columns.Add(new Column { X = shelf.X, Width = w, Used = h + gap });
                        Put(s, item, shelf.X, shelf.Y, h, rotate, height, labelHeight);
                        shelf.X += w + gap;
                        placed = true;
                    }

                    if (placed) break;
                }

                if (!placed && s.Y + h <= height + 1e-9)
                {
                    var shelf = new Shelf { Y = s.Y, Height = h, X = w + gap };
                    shelf.Columns.Add(new Column { X = 0, Width = w, Used = h + gap });
                    s.Shelves.Add(shelf);
                    Put(s, item, 0, s.Y, h, rotate, height, labelHeight);
                    s.Y += h + gap;
                    placed = true;
                }

                if (placed) break;
            }
        }

        return [.. sheets.Select(s => s.Items)];
    }

    /// <summary>Pone la pieza con su caja empezando en (x, alto − yArriba − h + rótulo), como poner() de mecanica.py.</summary>
    private static void Put(Sheet s, NestItem item, double x, double yTop, double h, bool rotate, double height, double labelHeight)
    {
        double y = height - yTop - h + labelHeight;
        var d = item.Drawing.Placed(x, y, rotate);
        var (min, _) = d.Bounds();
        s.Items.Add(new PlacedItem(item, d, rotate, min));
    }

    private sealed class Sheet
    {
        public List<Shelf> Shelves { get; } = [];
        public List<PlacedItem> Items { get; } = [];
        public double Y { get; set; }
    }

    private sealed class Shelf
    {
        public double Y { get; init; }
        public double Height { get; init; }
        public double X { get; set; }
        public List<Column> Columns { get; } = [];
    }

    private sealed class Column
    {
        public double X { get; init; }
        public double Width { get; init; }
        public double Used { get; set; }
    }
}

/// <summary>Una pieza no cabe en la hoja: bloquea la exportación (§8).</summary>
public sealed class NestingException : Exception
{
    public NestingException()
    {
    }

    public NestingException(string message)
        : base(message)
    {
    }

    public NestingException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public NestingException(string piece, string message)
        : base(message) => Piece = piece;

    public string Piece { get; } = "";
}
