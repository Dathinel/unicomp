// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Xml.Linq;

namespace Unicomp.Core.Fabrication;

/// <summary>Una pieza traída de un SVG o un DXF: su dibujo con la esquina de abajo a la izquierda en el origen, el área neta y los agujeros.</summary>
public sealed record ImportedSheetPiece(Drawing2D Drawing, double Area, int Holes, double Width, double Height);

/// <summary>
/// Importa láminas desde SVG o DXF (diseno-mecanica.md §6, M1.5): lee path (M, L, H, V, A, C, Q y Z), polyline, polygon, circle,
/// rect y line en SVG, y LINE, ARC, CIRCLE, POLYLINE/VERTEX, LWPOLYLINE y TEXT en DXF; agrupa los contornos de corte por inclusión
/// (contorno exterior y sus agujeros) y saca una pieza por grupo. Si el archivo ya trae el kerf compensado, se le quita.
/// </summary>
// shortcut: no aplica transform de SVG (los de mecanica.py y los de Unicomp no los usan en la geometría); habría que componerlos si se importan de Inkscape.
public static class SheetImport
{
    public static List<ImportedSheetPiece> FromSvg(string svg, double kerfToRemove = 0)
    {
        var doc = XDocument.Parse(svg);
        var root = doc.Root ?? throw new FormatException("SVG vacío.");
        double vbW, vbH, scale = 1;
        var vb = ((string?)root.Attribute("viewBox"))?.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries).Select(Num).ToArray();
        double width = Length((string?)root.Attribute("width")), height = Length((string?)root.Attribute("height"));
        if (vb is { Length: 4 })
        {
            (vbW, vbH) = (vb[2], vb[3]);
            if (width > 0) scale = width / vbW;
        }
        else
        {
            (vbW, vbH) = (width, height);
        }

        double H = vbH;
        Pt Map(double x, double y) => new(x * scale, (H - y) * scale);
        var d = new Drawing2D();
        foreach (var e in root.Descendants())
        {
            var layer = LayerOf(e);
            string name = e.Name.LocalName;
            switch (name)
            {
                case "path":
                    foreach (var p in ParsePath((string?)e.Attribute("d") ?? "", Map, scale)) d.Polylines.Add(p with { Layer = layer });
                    break;
                case "polyline" or "polygon":
                {
                    var n = Numbers((string?)e.Attribute("points") ?? "");
                    var pts = new List<Vertex>();
                    for (int i = 0; i + 1 < n.Count; i += 2)
                    {
                        var q = Map(n[i], n[i + 1]);
                        pts.Add(new Vertex(q.X, q.Y));
                    }

                    if (pts.Count > 1) d.Polylines.Add(new Polyline(layer, pts, name == "polygon"));
                    break;
                }

                case "circle":
                {
                    var c = Map(Attr(e, "cx"), Attr(e, "cy"));
                    d.Circles.Add(new Circle(layer, c.X, c.Y, Attr(e, "r") * scale));
                    break;
                }

                case "rect":
                {
                    double x = Attr(e, "x"), y = Attr(e, "y"), w = Attr(e, "width"), h = Attr(e, "height");
                    d.Polylines.Add(new Polyline(layer, [.. new[] { Map(x, y + h), Map(x + w, y + h), Map(x + w, y), Map(x, y) }.Select(q => new Vertex(q.X, q.Y))], true));
                    break;
                }

                case "line":
                {
                    Pt a = Map(Attr(e, "x1"), Attr(e, "y1")), b = Map(Attr(e, "x2"), Attr(e, "y2"));
                    d.Polylines.Add(new Polyline(layer, [new Vertex(a.X, a.Y), new Vertex(b.X, b.Y)], false));
                    break;
                }

                case "text":
                {
                    var q = Map(Attr(e, "x"), Attr(e, "y"));
                    double size = Attr(e, "font-size") * scale;
                    d.Texts.Add(new TextItem(Layer.Engrave, q.X, q.Y, size > 0 ? size : 2, e.Value));
                    break;
                }
            }
        }

        return Group(d, kerfToRemove);
    }

    public static List<ImportedSheetPiece> FromDxf(string dxf, double kerfToRemove = 0)
    {
        ArgumentNullException.ThrowIfNull(dxf);
        var lines = dxf.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        var pairs = new List<(int Code, string Value)>();
        for (int i = 0; i + 1 < lines.Length; i += 2)
            if (int.TryParse(lines[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int code)) pairs.Add((code, lines[i + 1].Trim()));
        int start = pairs.FindIndex(p => p.Code == 2 && p.Value == "ENTITIES");
        if (start < 0) throw new FormatException("El DXF no tiene sección ENTITIES.");
        var d = new Drawing2D();
        var loose = new List<(Layer Layer, Vertex A, Pt B)>();
        int k = start + 1;
        while (k < pairs.Count && !(pairs[k].Code == 0 && pairs[k].Value == "ENDSEC"))
        {
            string kind = pairs[k].Value;
            var g = new List<(int Code, string Value)>();
            k++;
            while (k < pairs.Count && pairs[k].Code != 0) g.Add(pairs[k++]);
            double V(int code, double def = 0) => g.Where(p => p.Code == code).Select(p => Num(p.Value)).DefaultIfEmpty(def).First();
            var layer = LayerFromName(g.FirstOrDefault(p => p.Code == 8).Value ?? "");
            switch (kind)
            {
                case "LINE":
                    loose.Add((layer, new Vertex(V(10), V(20)), new Pt(V(11), V(21))));
                    break;
                case "ARC":
                {
                    double r = V(40), a0 = V(50) * Math.PI / 180, a1 = V(51) * Math.PI / 180;
                    double sweep = a1 - a0;
                    while (sweep <= 0) sweep += 2 * Math.PI;
                    Pt c = new(V(10), V(20));
                    loose.Add((layer, new Vertex(c.X + r * Math.Cos(a0), c.Y + r * Math.Sin(a0), Geometry2D.BulgeOf(sweep)), new Pt(c.X + r * Math.Cos(a1), c.Y + r * Math.Sin(a1))));
                    break;
                }

                case "CIRCLE":
                    d.Circles.Add(new Circle(layer, V(10), V(20), V(40)));
                    break;
                case "TEXT":
                {
                    // El segundo punto (11, 21) solo vale con una justificación distinta de la de por defecto (72 o 73 ≠ 0); si no, el de inserción.
                    bool aligned = V(72) != 0 || V(73) != 0;
                    d.Texts.Add(new TextItem(layer, aligned ? V(11, V(10)) : V(10), aligned ? V(21, V(20)) : V(20), V(40, 2), g.FirstOrDefault(p => p.Code == 1).Value ?? "", V(50)));
                }

                    break;
                case "LWPOLYLINE":
                {
                    var pts = new List<Vertex>();
                    foreach (var (code, value) in g)
                    {
                        if (code == 10) pts.Add(new Vertex(Num(value), 0));
                        else if (code == 20 && pts.Count > 0) pts[^1] = pts[^1] with { Y = Num(value) };
                        else if (code == 42 && pts.Count > 0) pts[^1] = pts[^1] with { Bulge = Num(value) };
                    }

                    d.Polylines.Add(new Polyline(layer, pts, ((int)V(70) & 1) == 1));
                    break;
                }

                case "POLYLINE":
                {
                    bool closed = ((int)V(70) & 1) == 1;
                    var pts = new List<Vertex>();
                    while (k < pairs.Count && pairs[k].Value == "VERTEX")
                    {
                        var vg = new List<(int Code, string Value)>();
                        k++;
                        while (k < pairs.Count && pairs[k].Code != 0) vg.Add(pairs[k++]);
                        double W(int code) => vg.Where(p => p.Code == code).Select(p => Num(p.Value)).DefaultIfEmpty(0).First();
                        pts.Add(new Vertex(W(10), W(20), W(42)));
                    }

                    if (k < pairs.Count && pairs[k].Value == "SEQEND")
                    {
                        k++;
                        while (k < pairs.Count && pairs[k].Code != 0) k++;
                    }

                    d.Polylines.Add(new Polyline(layer, pts, closed));
                    break;
                }
            }
        }

        d.Polylines.AddRange(Chain(loose));
        return Group(d, kerfToRemove);
    }

    /// <summary>Encadena LINE y ARC sueltos por sus extremos (a 0,01 mm) en polilíneas; las que vuelven al inicio quedan cerradas.</summary>
    private static IEnumerable<Polyline> Chain(List<(Layer Layer, Vertex A, Pt B)> segs)
    {
        const double tol = 0.01;
        var left = new List<(Layer Layer, Vertex A, Pt B)>(segs);
        while (left.Count > 0)
        {
            var first = left[0];
            left.RemoveAt(0);
            var pts = new List<Vertex> { first.A };
            Pt end = first.B;
            bool grown = true;
            while (grown && (end - pts[0].P).Length > tol)
            {
                grown = false;
                for (int i = 0; i < left.Count; i++)
                {
                    var s = left[i];
                    if (s.Layer != first.Layer) continue;
                    if ((s.A.P - end).Length <= tol)
                    {
                        pts.Add(s.A);
                        end = s.B;
                    }
                    else if ((s.B - end).Length <= tol)
                    {
                        pts.Add(new Vertex(s.B.X, s.B.Y, -s.A.Bulge));
                        end = s.A.P;
                    }
                    else
                    {
                        continue;
                    }

                    left.RemoveAt(i);
                    grown = true;
                    break;
                }
            }

            bool closed = (end - pts[0].P).Length <= tol;
            if (!closed) pts.Add(new Vertex(end.X, end.Y));
            yield return new Polyline(first.Layer, pts, closed);
        }
    }

    /// <summary>Contornos de corte cerrados agrupados por inclusión: profundidad par = pieza; impar = agujero de su contenedor inmediato.</summary>
    public static List<ImportedSheetPiece> Group(Drawing2D d, double kerfToRemove)
    {
        ArgumentNullException.ThrowIfNull(d);
        if (kerfToRemove != 0) d = KerfOffset.Compensate(d, -kerfToRemove);
        var loops = d.Polylines.Where(p => p.Layer == Layer.Cut && p.Closed).Select(p => (Poly: (object)p, Flat: Geometry2D.Flatten(p), Area: Math.Abs(Geometry2D.Area(p.Vertices))))
            .Concat(d.Circles.Where(c => c.Layer == Layer.Cut).Select(c => (Poly: (object)c, Flat: Geometry2D.Flatten(Geometry2D.CircleAsPolyline(c)), Area: Math.PI * c.R * c.R)))
            .ToList();
        var parent = new int[loops.Count];
        var depth = new int[loops.Count];
        for (int i = 0; i < loops.Count; i++)
        {
            parent[i] = -1;
            double best = double.MaxValue;
            for (int j = 0; j < loops.Count; j++)
            {
                if (i == j || loops[j].Area <= loops[i].Area || !Geometry2D.Contains(loops[j].Flat, loops[i].Flat[0])) continue;
                depth[i]++;
                if (loops[j].Area < best)
                {
                    best = loops[j].Area;
                    parent[i] = j;
                }
            }
        }

        var pieces = new List<(int Outer, Drawing2D D, double Area, int Holes)>();
        var index = new Dictionary<int, int>();
        for (int i = 0; i < loops.Count; i++)
        {
            if (depth[i] % 2 != 0) continue;
            index[i] = pieces.Count;
            var pd = new Drawing2D();
            AddLoop(pd, loops[i].Poly);
            pieces.Add((i, pd, loops[i].Area, 0));
        }

        for (int i = 0; i < loops.Count; i++)
        {
            if (depth[i] % 2 == 0 || parent[i] < 0 || !index.TryGetValue(parent[i], out int pi)) continue;
            AddLoop(pieces[pi].D, loops[i].Poly);
            pieces[pi] = pieces[pi] with { Area = pieces[pi].Area - loops[i].Area, Holes = pieces[pi].Holes + 1 };
        }

        // Lo demás (trazos abiertos, grabado, textos) va a la pieza más chica que contiene su primer punto.
        int Owner(Pt q)
        {
            int best = -1;
            double area = double.MaxValue;
            foreach (var (outer, pi) in index)
                if (loops[outer].Area < area && Geometry2D.Contains(loops[outer].Flat, q))
                {
                    best = pi;
                    area = loops[outer].Area;
                }

            return best;
        }

        foreach (var p in d.Polylines.Where(p => p.Layer != Layer.Cut || !p.Closed))
            if (Owner(p.Vertices[0].P) is >= 0 and var o) pieces[o].D.Polylines.Add(p);
        foreach (var c in d.Circles.Where(c => c.Layer != Layer.Cut))
            if (Owner(c.Center) is >= 0 and var o) pieces[o].D.Circles.Add(c);
        foreach (var t in d.Texts)
            if (Owner(new Pt(t.X, t.Y)) is >= 0 and var o) pieces[o].D.Texts.Add(t);

        return [.. pieces.Select(p =>
        {
            var placed = p.D.Placed(0, 0, false);
            var (_, max) = placed.Bounds();
            return new ImportedSheetPiece(placed, p.Area, p.Holes, max.X, max.Y);
        })];
    }

    private static void AddLoop(Drawing2D d, object loop)
    {
        if (loop is Polyline p) d.Polylines.Add(p);
        else d.Circles.Add((Circle)loop);
    }

    private static Layer LayerOf(XElement e)
    {
        for (var x = e; x is not null; x = x.Parent)
        {
            string? stroke = (string?)x.Attribute("stroke") ?? StyleValue((string?)x.Attribute("style"), "stroke");
            if (stroke is null || stroke == "none") continue;
            stroke = stroke.ToUpperInvariant();
            if (stroke is "#FF0000" or "#F00" or "RED") return Layer.Cut;
            if (stroke is "#0000FF" or "#00F" or "BLUE") return Layer.Fold;
            if (stroke is "#FF8000") return Layer.Glue;
            if (stroke is "#808080" or "GRAY" or "GREY") return Layer.Reference;
            return Layer.Engrave;
        }

        return Layer.Cut;
    }

    private static string? StyleValue(string? style, string key) =>
        style?.Split(';').Select(s => s.Split(':')).Where(kv => kv.Length == 2 && kv[0].Trim() == key).Select(kv => kv[1].Trim()).FirstOrDefault();

    private static Layer LayerFromName(string name) => name.ToUpperInvariant() switch
    {
        "CORTE" or "CUT" or "0" => Layer.Cut,
        "DOBLEZ" or "FOLD" => Layer.Fold,
        "PEGANTE" or "GLUE" => Layer.Glue,
        "REFERENCIA" or "REFERENCE" => Layer.Reference,
        _ => Layer.Engrave,
    };

    private static double Attr(XElement e, string name) => (string?)e.Attribute(name) is { } s ? Num(s) : 0;

    private static double Length(string? s)
    {
        s = s?.Trim();
        if (string.IsNullOrEmpty(s)) return 0;
        // Las unidades absolutas de CSS (96 px = 72 pt = 6 pc = 1 in); sin unidad, px. Un porcentaje no dice el tamaño: manda el viewBox.
        foreach (var (unit, mm) in new[] { ("mm", 1.0), ("cm", 10), ("in", 25.4), ("pt", 25.4 / 72), ("pc", 25.4 / 6), ("px", 25.4 / 96) })
            if (s.EndsWith(unit, StringComparison.OrdinalIgnoreCase)) return Num(s[..^2]) * mm;
        return s.EndsWith('%') ? 0 : Num(s) * 25.4 / 96;
    }

    private static double Num(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static List<double> Numbers(string s)
    {
        var r = new List<double>();
        int i = 0;
        while (i < s.Length)
        {
            if (!(char.IsDigit(s[i]) || s[i] is '-' or '+' or '.'))
            {
                i++;
                continue;
            }

            int j = i + 1;
            bool dot = s[i] == '.';
            while (j < s.Length && (char.IsDigit(s[j]) || (s[j] == '.' && !dot) || s[j] is 'e' or 'E' || (s[j] is '-' or '+' && s[j - 1] is 'e' or 'E')))
            {
                if (s[j] == '.') dot = true;
                j++;
            }

            r.Add(Num(s[i..j]));
            i = j;
        }

        return r;
    }

    /// <summary>Datos de un path de SVG a polilíneas (en el marco de la hoja, y hacia arriba); las curvas de Bézier se parten en 16 rectas.</summary>
    private static List<Polyline> ParsePath(string data, Func<double, double, Pt> map, double scale)
    {
        var result = new List<Polyline>();
        var pts = new List<Vertex>();
        double cx = 0, cy = 0, sx = 0, sy = 0;
        int i = 0;
        char cmd = 'M';
        void Flush(bool closed)
        {
            if (pts.Count > 1) result.Add(new Polyline(Layer.Cut, [.. pts], closed));
            pts = [];
        }

        void To(double x, double y, double bulge = 0)
        {
            if (pts.Count > 0 && bulge != 0) pts[^1] = pts[^1] with { Bulge = bulge };
            var q = map(x, y);
            pts.Add(new Vertex(q.X, q.Y));
            cx = x;
            cy = y;
        }

        List<double> Args(int n)
        {
            var list = new List<double>();
            while (list.Count < n)
            {
                while (i < data.Length && (char.IsWhiteSpace(data[i]) || data[i] == ',')) i++;
                int j = i;
                if (j < data.Length && data[j] is '-' or '+') j++;
                bool dot = false;
                while (j < data.Length && (char.IsDigit(data[j]) || (data[j] == '.' && !dot) || data[j] is 'e' or 'E' || (data[j] is '-' or '+' && data[j - 1] is 'e' or 'E')))
                {
                    if (data[j] == '.') dot = true;
                    j++;
                }

                if (j == i) throw new FormatException($"path: se esperaba un número en «{data[i..Math.Min(data.Length, i + 20)]}».");
                list.Add(Num(data[i..j]));
                i = j;
            }

            return list;
        }

        bool MoreNumbers()
        {
            while (i < data.Length && (char.IsWhiteSpace(data[i]) || data[i] == ',')) i++;
            return i < data.Length && (char.IsDigit(data[i]) || data[i] is '-' or '+' or '.');
        }

        while (true)
        {
            while (i < data.Length && (char.IsWhiteSpace(data[i]) || data[i] == ',')) i++;
            if (i >= data.Length) break;
            if (char.IsLetter(data[i])) cmd = data[i++];
            bool rel = char.IsLower(cmd);
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                {
                    Flush(false);
                    var a = Args(2);
                    To(a[0] + (rel ? cx : 0), a[1] + (rel ? cy : 0));
                    (sx, sy) = (cx, cy);
                    cmd = rel ? 'l' : 'L';
                    while (MoreNumbers())
                    {
                        a = Args(2);
                        To(a[0] + (rel ? cx : 0), a[1] + (rel ? cy : 0));
                    }

                    break;
                }

                case 'L':
                    do
                    {
                        var a = Args(2);
                        To(a[0] + (rel ? cx : 0), a[1] + (rel ? cy : 0));
                    }
                    while (MoreNumbers());
                    break;
                case 'H':
                    do To(Args(1)[0] + (rel ? cx : 0), cy);
                    while (MoreNumbers());
                    break;
                case 'V':
                    do To(cx, Args(1)[0] + (rel ? cy : 0));
                    while (MoreNumbers());
                    break;
                case 'A':
                    do
                    {
                        var a = Args(7);
                        double x = a[5] + (rel ? cx : 0), y = a[6] + (rel ? cy : 0);
                        double r = Math.Max(a[0], a[1]), chord = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                        r = Math.Max(r, chord / 2);
                        double theta = 2 * Math.Asin(Math.Min(1, chord / (2 * r)));
                        if (a[3] != 0) theta = 2 * Math.PI - theta;
                        // En SVG (y hacia abajo) sweep-flag 1 es horario a la vista: en el marco con y hacia arriba es negativo.
                        double sweep = a[4] != 0 ? -theta : theta;
                        To(x, y, Geometry2D.BulgeOf(sweep));
                    }
                    while (MoreNumbers());
                    break;
                case 'C' or 'Q':
                {
                    bool cubic = char.ToUpperInvariant(cmd) == 'C';
                    do
                    {
                        var a = Args(cubic ? 6 : 4);
                        if (rel) for (int k = 0; k < a.Count; k += 2) (a[k], a[k + 1]) = (a[k] + cx, a[k + 1] + cy);
                        double x0 = cx, y0 = cy;
                        for (int s = 1; s <= 16; s++)
                        {
                            double t = s / 16.0, u = 1 - t;
                            double x = cubic ? u * u * u * x0 + 3 * u * u * t * a[0] + 3 * u * t * t * a[2] + t * t * t * a[4] : u * u * x0 + 2 * u * t * a[0] + t * t * a[2];
                            double y = cubic ? u * u * u * y0 + 3 * u * u * t * a[1] + 3 * u * t * t * a[3] + t * t * t * a[5] : u * u * y0 + 2 * u * t * a[1] + t * t * a[3];
                            To(x, y);
                        }
                    }
                    while (MoreNumbers());
                    break;
                }

                case 'Z':
                    if (pts.Count > 1 && (pts[^1].P - pts[0].P).Length < 1e-6 * Math.Max(1, scale)) pts.RemoveAt(pts.Count - 1);
                    Flush(true);
                    (cx, cy) = (sx, sy);
                    break;
                default:
                    throw new FormatException($"path: la orden «{cmd}» no se lee.");
            }
        }

        Flush(false);
        return result;
    }
}
