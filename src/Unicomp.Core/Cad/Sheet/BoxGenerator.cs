// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;

namespace Unicomp.Core.Cad;

/// <summary>Fondo de la caja: con dedos entre las paredes, una base más grande con lengüetas pasantes (la de la estación) o sin fondo.</summary>
public enum BoxBottom { Fingers, Plate, None }

/// <summary>Arriba: abierta, tapa con dedos o tejado a dos aguas (frontones en los lados cortos y dos techos con ranuras).</summary>
public enum BoxTop { Open, Fingers, Gable }

/// <summary>
/// Una caja para cortar (diseno-cad.md §5.1) con todas las medidas ya evaluadas (mm y grados). L va en x, W en y y H en z; con
/// <see cref="Inner"/> son interiores. Fingers es el número de dedos en las esquinas verticales (impar; 0 para ajustarlo a
/// <see cref="FingerWidth"/>, que se pide entre 2 y 3 T). Clearance es la holgura de encaje de las ranuras (regla Slot: 0 a 0,2 mm).
/// </summary>
public sealed record BoxSpec(double L, double W, double H, double T)
{
    public bool Inner { get; init; }
    public int Fingers { get; init; }
    public double FingerWidth { get; init; } = double.NaN;
    public double Clearance { get; init; }
    public BoxBottom Bottom { get; init; } = BoxBottom.Fingers;
    public double PlateLeft { get; init; } = 10;
    public double PlateRight { get; init; } = 10;
    public double PlateFront { get; init; } = 10;
    public double PlateBack { get; init; } = 10;
    /// <summary>Lengüetas pasantes de cada pared en la base: en los lados largos (L) y en los cortos (W), repartidas a len/(n + 1).</summary>
    public int TabsLong { get; init; } = 3;
    public int TabsShort { get; init; } = 2;
    public double TabWidth { get; init; } = 20;
    public BoxTop Top { get; init; } = BoxTop.Open;
    public double Slope { get; init; } = 30;
    /// <summary>Alero sobre las paredes largas, medido por la pendiente, y sobre los frontones.</summary>
    public double EaveSide { get; init; } = 20;
    public double EaveGable { get; init; } = 15;
    public double RoofTab { get; init; } = 15;
    public IReadOnlyDictionary<string, string> Names { get; init; } = new Dictionary<string, string>();

    public double FingerTarget => double.IsNaN(FingerWidth) ? 2.5 * T : FingerWidth;
}

/// <summary>Una pared de la caja: su clave (front, back, left, right, bottom, top, roof1, roof2), su nombre, su contorno antihorario y sus agujeros (ranuras), en su marco.</summary>
public sealed record BoxPanel(string Key, string Name, IReadOnlyList<Pt> Outline, IReadOnlyList<IReadOnlyList<Pt>> Holes, Frame3d Frame);

/// <summary>Una ranura con su lengüeta (regla Slot): qué pared lleva la ranura, cuál la pestaña, el ancho dibujado y el espesor de la pestaña.</summary>
public sealed record BoxSlot(string SlotPanel, string TabPanel, double Width, double Thickness)
{
    public double Play => Width - Thickness;
}

/// <summary>
/// El generador de cajas de láminas (diseno-cad.md §5.1): paredes con dedos en las esquinas (las del frente y el fondo se quedan las
/// filas pares, como en mecanica.py), fondo con dedos o base con lengüetas pasantes, y tapa con dedos o tejado a dos aguas. Las
/// medidas salen ya evaluadas: la operación «Caja de láminas» las evalúa con T del material de la instancia, así que cambiar el
/// material regenera todo en cadena (D-018).
/// </summary>
public static class BoxGenerator
{
    public static readonly IReadOnlyDictionary<string, string> DefaultNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["front"] = "Frente", ["back"] = "Fondo", ["left"] = "Lado izquierdo", ["right"] = "Lado derecho",
        ["bottom"] = "Base", ["top"] = "Tapa", ["roof1"] = "Techo 1", ["roof2"] = "Techo 2",
    };

    /// <summary>Número impar de tramos para un largo con el ancho objetivo (al menos 1; 3 si caben tres de T).</summary>
    public static int OddCount(double length, double target, double t)
    {
        if (length <= 0) return 1;
        int n = Math.Max(1, (int)Math.Round(length / target));
        if (n % 2 == 0)
            n = Math.Abs(length / (n - 1) - target) <= Math.Abs(length / (n + 1) - target) && n > 1 ? n - 1 : n + 1;
        if (n < 3 && length >= 3 * t) n = 3;
        return n;
    }

    public static (List<BoxPanel> Panels, List<BoxSlot> Slots) Build(BoxSpec s)
    {
        ArgumentNullException.ThrowIfNull(s);
        double t = s.T;
        if (t <= 0) throw new FeatureException("La caja necesita el espesor T del material: póngale material a la pieza en Mecánica.");
        double l = s.L, w = s.W, h = s.H;
        if (s.Inner)
        {
            l += 2 * t;
            w += 2 * t;
            if (s.Bottom == BoxBottom.Fingers) h += t;
            if (s.Top == BoxTop.Fingers) h += t;
        }
        if (l <= 4 * t || w <= 4 * t || h <= 2 * t) throw new FeatureException($"La caja es muy pequeña para láminas de {Mm(t)}: cada lado tiene que pasar de 4 T.");
        if (s.Clearance < 0) throw new FeatureException("La holgura de encaje no puede ser negativa.");
        if (s.Top == BoxTop.Gable && (s.Slope <= 0 || s.Slope >= 80)) throw new FeatureException("La pendiente del tejado tiene que estar entre 0 y 80°.");
        int n = s.Fingers > 0 ? s.Fingers : OddCount(h, s.FingerTarget, t);
        if (n % 2 == 0) throw new FeatureException("El número de dedos de las esquinas tiene que ser impar (las dos esquinas iguales).");
        if (h / n < t) throw new FeatureException($"Los dedos salen de {Mm(h / n)}, menos que el espesor: ponga menos dedos.");

        string Name(string key) => s.Names.TryGetValue(key, out var v) && v.Length > 0 ? v : DefaultNames[key];
        var panels = new List<BoxPanel>();
        var slots = new List<BoxSlot>();
        double hs = h / n;

        // Las paredes: front y back (largo l) se quedan las filas pares de las esquinas; left y right (largo w), las impares.
        foreach (var (key, len, owns) in new[] { ("front", l, true), ("back", l, true), ("left", w, false), ("right", w, false) })
        {
            double Left(int j) => (j % 2 == 0) == owns ? 0 : t;
            double Right(int j) => len - Left(j);
            var pts = new List<Pt>();
            // Abajo, de izquierda a derecha: (u0, u1, v) por tramo.
            foreach (var (u0, u1, v) in BottomEdge(s, len, Left(0), Right(0), t, owns ? s.TabsLong : s.TabsShort)) { pts.Add(new(u0, v)); pts.Add(new(u1, v)); }
            for (int j = 0; j < n; j++) { pts.Add(new(Right(j), j * hs)); pts.Add(new(Right(j), (j + 1) * hs)); }
            if (s.Top == BoxTop.Gable && !owns)
            {
                // Frontón: el triángulo sobre la línea de alero, con una pestaña en el medio de cada faldón para los techos.
                double ht = len / 2 * Math.Tan(s.Slope * Math.PI / 180), slopeLength = len / 2 / Math.Cos(s.Slope * Math.PI / 180);
                var apex = new Pt(len / 2, h + ht);
                pts.AddRange(Tramo(new Pt(len, h), apex, slopeLength / 2, s.RoofTab, t));
                pts.AddRange(Tramo(apex, new Pt(0, h), slopeLength / 2, s.RoofTab, t));
                pts.Add(new Pt(0, h));
            }
            else
                foreach (var (u0, u1, v) in TopEdge(s, len, Left(n - 1), Right(n - 1), t, h).Reverse()) { pts.Add(new(u1, v)); pts.Add(new(u0, v)); }
            for (int j = n - 1; j >= 0; j--) { pts.Add(new(Left(j), (j + 1) * hs)); pts.Add(new(Left(j), j * hs)); }
            var frame = key switch
            {
                "front" => new Frame3d(new Point3d(0, t, 0), new Point3d(1, 0, 0), new Point3d(0, -1, 0)),
                "back" => new Frame3d(new Point3d(l, w - t, 0), new Point3d(-1, 0, 0), new Point3d(0, 1, 0)),
                "left" => new Frame3d(new Point3d(t, w, 0), new Point3d(0, -1, 0), new Point3d(-1, 0, 0)),
                _ => new Frame3d(new Point3d(l - t, 0, 0), new Point3d(0, 1, 0), new Point3d(1, 0, 0)),
            };
            panels.Add(new BoxPanel(key, Name(key), SheetGeometry.Clean(pts), [], frame));
        }

        switch (s.Bottom)
        {
            case BoxBottom.Fingers:
                panels.Add(new BoxPanel("bottom", Name("bottom"), Lid(s, l, w, t), [], new Frame3d(default, new Point3d(1, 0, 0), new Point3d(0, 0, 1))));
                break;
            case BoxBottom.Plate:
            {
                double bl = s.PlateLeft + l + s.PlateRight, bw = s.PlateFront + w + s.PlateBack, c = s.Clearance;
                if (s.PlateLeft < 0 || s.PlateRight < 0 || s.PlateFront < 0 || s.PlateBack < 0) throw new FeatureException("Los márgenes de la base no pueden ser negativos.");
                var holes = new List<IReadOnlyList<Pt>>();
                Pt o = new(s.PlateLeft, s.PlateFront);
                // Ranuras de las lengüetas: ancho T + holgura (regla Slot) y largo de la lengüeta + holgura.
                foreach (var (key, y) in new[] { ("front", 0.0), ("back", w - t) })
                    foreach (double cx in Positions(l, s.TabsLong))
                    {
                        holes.Add(Rect(o.X + cx - (s.TabWidth + c) / 2, o.Y + y - c / 2, s.TabWidth + c, t + c));
                        slots.Add(new BoxSlot("bottom", key, t + c, t));
                    }
                foreach (var (key, x) in new[] { ("left", 0.0), ("right", l - t) })
                    foreach (double cy in Positions(w, s.TabsShort))
                    {
                        holes.Add(Rect(o.X + x - c / 2, o.Y + cy - (s.TabWidth + c) / 2, t + c, s.TabWidth + c));
                        slots.Add(new BoxSlot("bottom", key, t + c, t));
                    }
                panels.Add(new BoxPanel("bottom", Name("bottom"), Rect(0, 0, bl, bw), holes,
                    new Frame3d(new Point3d(-s.PlateLeft, -s.PlateFront, -t), new Point3d(1, 0, 0), new Point3d(0, 0, 1))));
                break;
            }
        }

        if (s.Top == BoxTop.Fingers)
            panels.Add(new BoxPanel("top", Name("top"), Lid(s, l, w, t), [], new Frame3d(new Point3d(0, 0, h - t), new Point3d(1, 0, 0), new Point3d(0, 0, 1))));
        else if (s.Top == BoxTop.Gable)
        {
            double a = s.Slope * Math.PI / 180, cos = Math.Cos(a), sin = Math.Sin(a), slopeLength = w / 2 / cos;
            double roofL = l + 2 * s.EaveGable, roofA = s.EaveSide + slopeLength, yc = s.EaveSide + slopeLength / 2, c = s.Clearance;
            if (s.RoofTab <= 0 || s.RoofTab >= slopeLength) throw new FeatureException("La pestaña del tejado tiene que caber en el faldón.");
            for (int k = 1; k <= 2; k++)
            {
                var holes = new List<IReadOnlyList<Pt>>();
                foreach (double xg in new[] { s.EaveGable, s.EaveGable + l - t })
                {
                    holes.Add(Rect(xg - c / 2, yc - (s.RoofTab + c) / 2, t + c, s.RoofTab + c));
                    slots.Add(new BoxSlot("roof" + k.ToString(System.Globalization.CultureInfo.InvariantCulture), (xg < l / 2) == (k == 1) ? "left" : "right", t + c, t));
                }
                // El techo 1 cae hacia y = 0 (el frente) y el 2 hacia el fondo; la cara de abajo de cada uno apoya en los faldones.
                var up = k == 1 ? new Point3d(0, cos, sin) : new Point3d(0, -cos, sin);
                var x = k == 1 ? new Point3d(1, 0, 0) : new Point3d(-1, 0, 0);
                var normal = k == 1 ? new Point3d(0, -sin, cos) : new Point3d(0, sin, cos);
                var eave = k == 1 ? new Point3d(-s.EaveGable, 0, h) : new Point3d(l + s.EaveGable, w, h);
                panels.Add(new BoxPanel("roof" + k.ToString(System.Globalization.CultureInfo.InvariantCulture), Name("roof" + k.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    Rect(0, 0, roofL, roofA), holes, new Frame3d(Vec.Sub(eave, Vec.Scale(up, s.EaveSide)), x, normal)));
            }
        }
        return (panels, slots);
    }

    /// <summary>Las posiciones de n lengüetas repartidas en un largo: len·k/(n + 1).</summary>
    private static IEnumerable<double> Positions(double length, int count) => Enumerable.Range(1, Math.Max(0, count)).Select(k => length * k / (count + 1));

    private static List<Pt> Rect(double x, double y, double w, double h) => [new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h)];

    /// <summary>tramo() de mecanica.py: de p0 a p1 (sin p1) con una pestaña centrada a <paramref name="at"/> de p0, de ancho w y profundidad t hacia la derecha del avance.</summary>
    private static List<Pt> Tramo(Pt p0, Pt p1, double at, double width, double t)
    {
        var e = (p1 - p0).Unit;
        var nrm = new Pt(e.Y, -e.X);
        Pt a = p0 + e * (at - width / 2), b = p0 + e * (at + width / 2);
        return [p0, a, a + nrm * t, b + nrm * t, b];
    }

    /// <summary>
    /// El borde de abajo de una pared, de Left(0) a Right(0), como tramos (u0, u1, v): recto, con lengüetas que bajan T a la base o con los
    /// dedos del fondo (en [T, len − T] se alternan: los pares son de la pared y los impares del fondo, que sube la pared T).
    /// </summary>
    private static IEnumerable<(double, double, double)> BottomEdge(BoxSpec s, double len, double u0, double u1, double t, int tabs)
    {
        switch (s.Bottom)
        {
            case BoxBottom.Plate:
            {
                double at = u0;
                foreach (double c in Positions(len, tabs))
                {
                    double a = c - s.TabWidth / 2, b = c + s.TabWidth / 2;
                    if (a < u0 + 1e-9 || b > u1 - 1e-9) throw new FeatureException("Las lengüetas de la base no caben en la pared: ponga menos o más estrechas.");
                    yield return (at, a, 0);
                    yield return (a, b, -t);
                    at = b;
                }
                yield return (at, u1, 0);
                break;
            }
            case BoxBottom.Fingers:
                foreach (var seg in Fingered(s, len, u0, u1, t, 0, t)) yield return seg;
                break;
            default:
                yield return (u0, u1, 0);
                break;
        }
    }

    private static IEnumerable<(double, double, double)> TopEdge(BoxSpec s, double len, double u0, double u1, double t, double h)
    {
        if (s.Top == BoxTop.Fingers)
            foreach (var seg in Fingered(s, len, u0, u1, t, h, h - t)) yield return seg;
        else yield return (u0, u1, h);
    }

    /// <summary>Tramos de un borde con dedos de una tapa o fondo: fuera de [T, len − T] y en los pares, a <paramref name="own"/>; en los impares, a <paramref name="notch"/>.</summary>
    private static IEnumerable<(double, double, double)> Fingered(BoxSpec s, double len, double u0, double u1, double t, double own, double notch)
    {
        int m = OddCount(len - 2 * t, s.FingerTarget, t);
        double step = (len - 2 * t) / m;
        if (u0 < t - 1e-9) yield return (u0, t, own);
        for (int k = 0; k < m; k++) yield return (t + k * step, t + (k + 1) * step, k % 2 == 0 ? own : notch);
        if (u1 > len - t + 1e-9) yield return (len - t, u1, own);
    }

    /// <summary>El fondo o la tapa con dedos: el rectángulo de las paredes menos T por lado, con dedos hasta la cara de fuera en los tramos impares.</summary>
    private static List<Pt> Lid(BoxSpec s, double l, double w, double t)
    {
        int mx = OddCount(l - 2 * t, s.FingerTarget, t), my = OddCount(w - 2 * t, s.FingerTarget, t);
        double sx = (l - 2 * t) / mx, sy = (w - 2 * t) / my;
        var pts = new List<Pt>();
        // Abajo (y = T, dedos hasta y = 0), derecha, arriba y a la izquierda, antihorario.
        for (int k = 0; k < mx; k++) { double y = k % 2 == 1 ? 0 : t; pts.Add(new(t + k * sx, y)); pts.Add(new(t + (k + 1) * sx, y)); }
        for (int k = 0; k < my; k++) { double x = k % 2 == 1 ? l : l - t; pts.Add(new(x, t + k * sy)); pts.Add(new(x, t + (k + 1) * sy)); }
        for (int k = mx - 1; k >= 0; k--) { double y = k % 2 == 1 ? w : w - t; pts.Add(new(t + (k + 1) * sx, y)); pts.Add(new(t + k * sx, y)); }
        for (int k = my - 1; k >= 0; k--) { double x = k % 2 == 1 ? 0 : t; pts.Add(new(x, t + (k + 1) * sy)); pts.Add(new(x, t + k * sy)); }
        return SheetGeometry.Clean(pts);
    }

    private static string Mm(double v) => string.Create(Mechanics.SpanishNumbers.Culture, $"{v:0.###} mm");
}
