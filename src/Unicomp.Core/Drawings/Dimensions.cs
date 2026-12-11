// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>
/// Lo acotable de una vista (a 1:1, mm de la pieza): su caja, sus circunferencias, sus arcos, sus vértices y las cotas de la intención de
/// diseño que caen en ella. Las anclas de <see cref="DrawingDimension"/> se resuelven contra esto.
/// </summary>
public sealed class ViewFeatures
{
    public double X0 { get; private init; }
    public double Y0 { get; private init; }
    public double X1 { get; private init; }
    public double Y1 { get; private init; }
    /// <summary>Circunferencias de la vista; <c>Name</c> es su nombre estable si sale de una entidad con nombre (ver <see cref="RoundName"/>).</summary>
    public List<(double X, double Y, double R, bool Visible, string? Name)> Circles { get; } = [];
    public List<(double X, double Y, double R, string? Name)> Arcs { get; } = [];
    public List<Pt> Points { get; } = [];
    public Dictionary<string, (DimensionKind Kind, Pt A, Pt B, double Value, double R)> Design { get; } = new(StringComparer.Ordinal);

    public const double Tolerance = 0.01;

    /// <summary>
    /// Of: <paramref name="names"/> son las circunferencias y arcos con nombre de la pieza ya llevados a esta vista (el círculo i del
    /// perfil de una lámina, la entidad de boceto de una modelada); el que coincide en centro y radio con uno de la vista le da su nombre.
    /// </summary>
    public static ViewFeatures Of(ProjectedView view, IEnumerable<DesignDimension>? design = null, IReadOnlyList<RoundName>? names = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        // La caja es la del contorno (visible y oculto): los ejes y el rayado sobresalen y no cuentan.
        var outline = new Drawing2D();
        outline.Polylines.AddRange(view.Lines.Polylines.Where(p => p.Layer is Layer.Visible or Layer.Hidden));
        outline.Circles.AddRange(view.Lines.Circles.Where(c => c.Layer is Layer.Visible or Layer.Hidden));
        var (min, max) = outline.Bounds();
        var f = new ViewFeatures { X0 = min.X, Y0 = min.Y, X1 = max.X, Y1 = max.Y };
        string? NameOf(double x, double y, double r) =>
            names?.FirstOrDefault(n => Near(n.X, x) && Near(n.Y, y) && Near(n.R, r))?.Name;
        foreach (var c in view.Lines.Circles.Where(c => c.Layer is Layer.Visible or Layer.Hidden))
            f.Circles.Add((c.X, c.Y, c.R, c.Layer == Layer.Visible, NameOf(c.X, c.Y, c.R)));
        foreach (var p in view.Lines.Polylines.Where(p => p.Layer is Layer.Visible or Layer.Hidden))
        {
            foreach (var v in p.Vertices) f.Points.Add(v.P);
            for (int i = 0; i < p.SegmentCount; i++)
            {
                var (a, b) = p.Segment(i);
                if (a.Bulge == 0 || p.Layer != Layer.Visible) continue;
                var (c, r) = Geometry2D.Arc(a.P, b.P, a.Bulge);
                f.Arcs.Add((c.X, c.Y, r, NameOf(c.X, c.Y, r)));
            }
        }

        if (view.Axes is { } axes && design is not null)
        {
            foreach (var d in design)
            {
                double facing = Math.Abs(Vec.Dot(Vec.Normalize(d.Axis), axes.Direction));
                if (d.Depth ? facing > 1e-3 : facing < 0.999) continue;
                var (ax, ay, _) = axes.Project(d.A);
                var (bx, by, _) = axes.Project(d.B);
                Pt a = new(ax, ay), b = new(bx, by);
                if (d.Kind is DimensionKind.Diameter or DimensionKind.Radius)
                {
                    f.Design[d.Key] = (d.Kind, a, a, d.Value, d.Radius);
                    continue;
                }
                double dx = Math.Abs(b.X - a.X), dy = Math.Abs(b.Y - a.Y);
                // shortcut: una cota inclinada del boceto no se pasa al plano (no hay cota alineada); va cuando haga falta.
                if (dx > 1e-6 && dy > 1e-6) continue;
                if (dx < 1e-6 && dy < 1e-6) continue;
                f.Design[d.Key] = (dx > dy ? DimensionKind.Horizontal : DimensionKind.Vertical, a, b, Math.Max(dx, dy), 0);
            }
        }
        return f;
    }

    public static string Num(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    public static string CircleAnchor(double x, double y, double r) => $"c:{Num(x)},{Num(y)},{Num(r)}";

    public static string ArcAnchor(double x, double y, double r) => $"a:{Num(x)},{Num(y)},{Num(r)}";

    public static string PointAnchor(Pt p) => $"p:{Num(p.X)},{Num(p.Y)}";

    /// <summary>Ancla de una circunferencia o un arco con nombre; tras la @, dónde estaba (para pintarla en rojo si se pierde).</summary>
    public static string NamedAnchor(string name, double x, double y, double r) => $"n:{name}@{Num(x)},{Num(y)},{Num(r)}";

    public static string CircleAnchor((double X, double Y, double R, bool Visible, string? Name) c) =>
        c.Name is { } n ? NamedAnchor(n, c.X, c.Y, c.R) : CircleAnchor(c.X, c.Y, c.R);

    public static string ArcAnchor((double X, double Y, double R, string? Name) a) =>
        a.Name is { } n ? NamedAnchor(n, a.X, a.Y, a.R) : ArcAnchor(a.X, a.Y, a.R);

    /// <summary>El punto del ancla (para una circunferencia o un arco, su centro) y su radio; null si ya no está en la vista.</summary>
    public (Pt Point, double Radius)? Resolve(string anchor, DimensionKind kind)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        bool vertical = kind == DimensionKind.Vertical;
        switch (anchor)
        {
            case "ext:xmin": return (new Pt(X0, vertical ? Y1 : Y0), 0);
            case "ext:xmax": return (new Pt(X1, vertical ? Y1 : Y0), 0);
            case "ext:ymin": return (new Pt(vertical ? X1 : X0, Y0), 0);
            case "ext:ymax": return (new Pt(vertical ? X1 : X0, Y1), 0);
        }
        if (Design.TryGetValue(anchor, out var dd)) return (dd.A, dd.R);
        if (anchor.StartsWith("n:", StringComparison.Ordinal))
        {
            int at = anchor.IndexOf('@', StringComparison.Ordinal);
            string name = at < 0 ? anchor[2..] : anchor[2..at];
            foreach (var c in Circles) if (c.Name == name) return (new Pt(c.X, c.Y), c.R);
            foreach (var a in Arcs) if (a.Name == name) return (new Pt(a.X, a.Y), a.R);
            return null;
        }
        var n = Coords(anchor);
        if (n is null) return null;
        if (anchor.StartsWith("c:", StringComparison.Ordinal) && n.Length == 3)
            foreach (var c in Circles) if (Near(c.X, n[0]) && Near(c.Y, n[1]) && Near(c.R, n[2])) return (new Pt(c.X, c.Y), c.R);
        if (anchor.StartsWith("a:", StringComparison.Ordinal) && n.Length == 3)
            foreach (var a in Arcs) if (Near(a.X, n[0]) && Near(a.Y, n[1]) && Near(a.R, n[2])) return (new Pt(a.X, a.Y), a.R);
        if (anchor.StartsWith("p:", StringComparison.Ordinal) && n.Length == 2)
            foreach (var p in Points) if (Near(p.X, n[0]) && Near(p.Y, n[1])) return (p, 0);
        return null;
    }

    /// <summary>Las coordenadas que lleva escritas el ancla (para dibujar en rojo una cota huérfana donde estaba).</summary>
    public static double[]? Coords(string anchor)
    {
        int colon = anchor.StartsWith("n:", StringComparison.Ordinal) ? anchor.IndexOf('@', StringComparison.Ordinal) : anchor.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0 || anchor.StartsWith("sk:", StringComparison.Ordinal) || anchor.StartsWith("ex:", StringComparison.Ordinal) || anchor.StartsWith("ext:", StringComparison.Ordinal)) return null;
        var parts = anchor[(colon + 1)..].Split(',');
        var values = new double[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i])) return null;
        return values;
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) <= Tolerance;
}

/// <summary>Una circunferencia o un arco con nombre estable, ya en las coordenadas de una vista.</summary>
public sealed record RoundName(string Name, double X, double Y, double R);

/// <summary>
/// Cotas automáticas (diseno-mecanica.md §7.3) y su regeneración: las automáticas salen de la geometría de cada vista y de la intención de
/// diseño; las tocadas por el alumno se guardan en el plano y se conservan mientras su ancla exista; las borradas no vuelven.
/// </summary>
public static class AutoDimensions
{
    /// <summary>Las automáticas de una vista, como DrawingDimension con AutoKey (= Id).</summary>
    public static List<DrawingDimension> For(string view, ViewFeatures f, bool hasTop, ISet<string> usedDesign, bool stockFront = false, bool round = false)
    {
        ArgumentNullException.ThrowIfNull(f);
        ArgumentNullException.ThrowIfNull(usedDesign);
        var dims = new List<DrawingDimension>();
        void Add(string key, DimensionKind kind, string prefix, params string[] anchors) =>
            dims.Add(new DrawingDimension($"{view}:{key}", view, kind, anchors) { AutoKey = $"{view}:{key}", Prefix = prefix });

        // Las de diseño primero: si una pieza modelada trae la cota de su boceto, esa es la que se escribe.
        var designDiameters = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, d) in f.Design.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (!usedDesign.Add(key)) continue;
            if (d.Kind is DimensionKind.Diameter or DimensionKind.Radius)
            {
                designDiameters.Add(ViewFeatures.Num(d.R));
                usedDesign.Add("r:" + ViewFeatures.Num(d.R));
            }
            dims.Add(new DrawingDimension(key, view, d.Kind, [key]) { AutoKey = key });
        }

        if (view == "section")
        {
            foreach (var g in f.Circles.GroupBy(c => ViewFeatures.Num(c.R)).OrderByDescending(g => g.First().R))
                Add($"dia:{g.Key}", DimensionKind.Diameter, "", ViewFeatures.CircleAnchor(g.First().X, g.First().Y, g.First().R));
            if (f.Circles.Count == 0)
            {
                Add("W", DimensionKind.Horizontal, "", "ext:xmin", "ext:xmax");
                Add("H", DimensionKind.Vertical, "", "ext:ymin", "ext:ymax");
            }
            return dims;
        }

        if (view == "iso") return dims;
        bool hasDesignLinear = f.Design.Values.Any(d => d.Kind is DimensionKind.Horizontal or DimensionKind.Vertical);
        if (view == "front")
        {
            Add("W", DimensionKind.Horizontal, "", "ext:xmin", "ext:xmax");
            Add("H", DimensionKind.Vertical, stockFront && round ? "Ø" : "", "ext:ymin", "ext:ymax");
            var holes = f.Circles.Where(c => c.Visible).ToList();
            // Las claves llevan el nombre de la circunferencia si lo tiene: una cota tocada o borrada la sigue cuando el agujero se mueve.
            foreach (var g in holes.GroupBy(c => ViewFeatures.Num(c.R)).OrderBy(g => g.First().R))
            {
                if (designDiameters.Contains(g.Key) || !usedDesign.Add("r:" + g.Key)) continue;
                var c = g.OrderBy(c => c.X).ThenBy(c => c.Y).First();
                Add($"dia:{c.Name ?? g.Key}", DimensionKind.Diameter, g.Count() > 1 ? $"{g.Count()}× " : "", ViewFeatures.CircleAnchor(c));
            }
            if (!hasDesignLinear)
            {
                // Centros de los agujeros en paralelo desde la esquina inferior izquierda (ISO 129-1, acotado en paralelo).
                foreach (var c in holes.GroupBy(c => ViewFeatures.Num(c.X)).Select(g => g.First()).Where(c => c.X - f.X0 > 0.05 && f.X1 - c.X > 0.05).OrderBy(c => c.X).Take(12))
                    Add($"x:{c.Name ?? ViewFeatures.Num(c.X)}", DimensionKind.Horizontal, "", "ext:xmin", ViewFeatures.CircleAnchor(c));
                foreach (var c in holes.GroupBy(c => ViewFeatures.Num(c.Y)).Select(g => g.First()).Where(c => c.Y - f.Y0 > 0.05 && f.Y1 - c.Y > 0.05).OrderBy(c => c.Y).Take(12))
                    Add($"y:{c.Name ?? ViewFeatures.Num(c.Y)}", DimensionKind.Vertical, "", "ext:ymin", ViewFeatures.CircleAnchor(c));
            }
            foreach (var g in f.Arcs.Where(a => a.R > 0.2 && !holes.Any(h => Math.Abs(h.R - a.R) < 0.01 && Math.Abs(h.X - a.X) < 0.01 && Math.Abs(h.Y - a.Y) < 0.01))
                         .GroupBy(a => ViewFeatures.Num(a.R)).OrderBy(g => g.First().R).Take(8))
            {
                if (designDiameters.Contains(g.Key)) continue;
                var a = g.First();
                Add($"R:{a.Name ?? g.Key}", DimensionKind.Radius, g.Count() > 1 ? $"{g.Count()}× " : "", ViewFeatures.ArcAnchor(a));
            }
        }
        else if (view == "top" && !f.Design.Values.Any(d => d.Kind == DimensionKind.Vertical))
            Add("T", DimensionKind.Vertical, "", "ext:ymin", "ext:ymax");
        if (view is "top" or "left")
        {
            // Los agujeros que solo se ven de frente en esta vista: su Ø aquí, una vez por radio en todo el plano.
            foreach (var g in f.Circles.Where(c => c.Visible).GroupBy(c => ViewFeatures.Num(c.R)).OrderBy(g => g.First().R))
            {
                if (designDiameters.Contains(g.Key) || !usedDesign.Add("r:" + g.Key)) continue;
                var c = g.OrderBy(c => c.X).ThenBy(c => c.Y).First();
                Add($"dia:{c.Name ?? g.Key}", DimensionKind.Diameter, g.Count() > 1 ? $"{g.Count()}× " : "", ViewFeatures.CircleAnchor(c));
            }
        }
        else if (view == "left" && !hasTop && !f.Design.Values.Any(d => d.Kind == DimensionKind.Horizontal))
            Add("T", DimensionKind.Horizontal, "", "ext:xmin", "ext:xmax");
        return dims;
    }

    /// <summary>
    /// Junta las automáticas (sin las borradas ni las que el alumno ya tocó) con las suyas y resuelve cada una contra su vista. Una manual
    /// cuya ancla no está queda huérfana.
    /// </summary>
    public static List<ResolvedDimension> Resolve(DrawingSheet sheet, IReadOnlyDictionary<string, ViewFeatures> views, IReadOnlyList<DrawingDimension> automatic)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(views);
        ArgumentNullException.ThrowIfNull(automatic);
        var touched = sheet.Dimensions.Where(d => d.AutoKey is not null).Select(d => d.AutoKey!).ToHashSet(StringComparer.Ordinal);
        var suppressed = sheet.Suppressed.ToHashSet(StringComparer.Ordinal);
        // Las tocadas de una vista que el alumno apagó no salen ni bloquean: vuelven al encenderla (como las anotaciones de una vista oculta).
        bool Off(string view) => view switch { "top" => !sheet.TopView, "left" => !sheet.SideView, "iso" => !sheet.Isometric, _ => false };
        var all = automatic.Where(a => !suppressed.Contains(a.AutoKey!) && !touched.Contains(a.AutoKey!)).Select(a => (Dim: a, Manual: false))
            .Concat(sheet.Dimensions.Where(d => !Off(d.View)).Select(d => (Dim: d, Manual: true)));
        var result = new List<ResolvedDimension>();
        foreach (var (d, manual) in all)
        {
            views.TryGetValue(d.View, out var f);
            var points = f is null ? null : d.Anchors.Select(a => f.Resolve(a, d.Kind)).ToList();
            // Una lineal va entre dos anclas; con una sola, solo si es una cota de diseño (sk:, ex:), que trae sus dos extremos.
            bool linear = d.Kind is DimensionKind.Horizontal or DimensionKind.Vertical;
            bool orphan = f is null || points!.Any(p => p is null) || d.Anchors.Count == 0
                || (linear && !(d.Anchors.Count == 2 || d.Anchors.Count == 1 && f.Design.ContainsKey(d.Anchors[0])));
            Pt a = default, b = default;
            double value = 0, radius = 0;
            var kind = d.Kind;
            if (!orphan)
            {
                if (d.Anchors.Count == 1 && f!.Design.TryGetValue(d.Anchors[0], out var dd))
                {
                    (a, b, value, radius, kind) = (dd.A, dd.B, dd.Value, dd.R, dd.Kind);
                }
                else if (kind is DimensionKind.Diameter or DimensionKind.Radius)
                {
                    (a, radius) = points![0]!.Value;
                    b = a;
                    value = kind == DimensionKind.Diameter ? 2 * radius : radius;
                }
                else
                {
                    a = points![0]!.Value.Point;
                    (b, radius) = points[1]!.Value;
                    value = kind == DimensionKind.Horizontal ? Math.Abs(b.X - a.X) : Math.Abs(b.Y - a.Y);
                }
            }
            else
            {
                // Donde estaba, para pintarla en rojo: cada extremo en su ancla si sigue en la vista, o en las coordenadas que el ancla lleva escritas.
                (Pt Point, double Radius)? End(int i) => i >= d.Anchors.Count ? null
                    : points?[i] ?? (ViewFeatures.Coords(d.Anchors[i]) is { Length: >= 2 } c ? (new Pt(c[0], c[1]), c.Length > 2 ? c[2] : 0) : null);
                var (first, second) = (End(0), End(1));
                if ((first ?? second) is { } start && (second ?? first) is { } end)
                {
                    (a, b, radius) = (start.Point, end.Point, end.Radius);
                    value = d.Value > 0 ? d.Value : kind switch
                    {
                        DimensionKind.Diameter => 2 * radius,
                        DimensionKind.Radius => radius,
                        DimensionKind.Horizontal => Math.Abs(b.X - a.X),
                        _ => Math.Abs(b.Y - a.Y),
                    };
                }
                else value = d.Value;
            }
            string side = kind switch
            {
                DimensionKind.Horizontal => d.Side is "above" ? "above" : "below",
                DimensionKind.Vertical => d.Side is "left" or "right" ? d.Side
                    : d.AutoKey is { } k && (k.Contains(":y:", StringComparison.Ordinal) || k.StartsWith("sk:", StringComparison.Ordinal)) ? "left" : "right",
                _ => "",
            };
            result.Add(new ResolvedDimension(d.Id, d.AutoKey, d.View, kind, a, b, value, radius)
            {
                Prefix = d.Prefix, Tolerance = d.Tolerance, Offset = d.Offset, Orphan = orphan, Manual = manual, Side = side, Anchors = d.Anchors,
            });
        }
        return result;
    }

    /// <summary>
    /// El alumno movió la cota a <paramref name="offset"/> mm del contorno, en el lado <paramref name="side"/> de la vista (null: el que ya
    /// tenía): queda guardada como suya. El lado se guarda tal cual, así que arrastrarla otra vez no la devuelve al de partida.
    /// </summary>
    public static DrawingSheet Move(DrawingSheet sheet, ResolvedDimension dim, double offset, string? side = null)
    {
        ArgumentNullException.ThrowIfNull(dim);
        if (!double.IsFinite(offset)) throw new ArgumentOutOfRangeException(nameof(offset), "La distancia de la cota no es un número.");
        if (side is not null && !DrawingSheet.Sides.Contains(side)) throw new ArgumentOutOfRangeException(nameof(side), side, "Lado desconocido.");
        return Touch(sheet, dim, d => d with { Offset = Math.Clamp(offset, 0, 500), Side = side ?? dim.Side });
    }

    /// <summary>Otra tolerancia (null: la general). La cota queda como del alumno.</summary>
    public static DrawingSheet SetTolerance(DrawingSheet sheet, ResolvedDimension dim, string? tolerance) => Touch(sheet, dim, d => d with { Tolerance = tolerance });

    /// <summary>Borra la cota: una automática pasa a la lista de suprimidas para que no vuelva; una manual se quita.</summary>
    public static DrawingSheet Delete(DrawingSheet sheet, ResolvedDimension dim)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(dim);
        var rest = sheet.Dimensions.Where(d => d.Id != dim.Id).ToList();
        var suppressed = sheet.Suppressed.ToList();
        if (dim.AutoKey is { } key && !suppressed.Contains(key)) suppressed.Add(key);
        return sheet with { Dimensions = rest, Suppressed = suppressed };
    }

    /// <summary>Vuelve a poner las automáticas borradas y quita las tocadas que salían de una automática.</summary>
    public static DrawingSheet RestoreAutomatic(DrawingSheet sheet)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        return sheet with { Suppressed = [], Dimensions = [.. sheet.Dimensions.Where(d => d.AutoKey is null)] };
    }

    /// <summary>Una cota nueva del alumno entre dos anclas de la vista (o una sola para Ø y R).</summary>
    public static DrawingSheet Add(DrawingSheet sheet, string view, DimensionKind kind, params string[] anchors)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        int n = 1;
        while (sheet.Dimensions.Any(d => d.Id == "D" + n.ToString(CultureInfo.InvariantCulture))) n++;
        return sheet with { Dimensions = [.. sheet.Dimensions, new DrawingDimension("D" + n.ToString(CultureInfo.InvariantCulture), view, kind, anchors)] };
    }

    private static DrawingSheet Touch(DrawingSheet sheet, ResolvedDimension dim, Func<DrawingDimension, DrawingDimension> change)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(dim);
        var list = sheet.Dimensions.ToList();
        int i = list.FindIndex(d => d.Id == dim.Id);
        if (i >= 0)
        {
            list[i] = change(dim.Orphan ? list[i] : list[i] with { Value = dim.Value });
            return sheet with { Dimensions = list };
        }
        // Una automática que se toca se guarda con las anclas con las que se resolvió (con nombre, si lo tienen).
        if (dim.AutoKey is null) return sheet;
        list.Add(change(new DrawingDimension(dim.AutoKey, dim.View, dim.Kind, dim.Anchors) { AutoKey = dim.AutoKey, Prefix = dim.Prefix, Tolerance = dim.Tolerance, Value = dim.Value }));
        return sheet with { Dimensions = list };
    }

}
