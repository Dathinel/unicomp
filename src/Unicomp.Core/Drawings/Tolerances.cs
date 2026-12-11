// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Drawings;

/// <summary>
/// Tolerancias generales de ISO 2768-1 (clases f, m, c y v) para medidas lineales, radios y chaflanes, y ángulos. Tablas 1, 2 y 3 de la
/// norma; las medidas por debajo de 0,5 mm llevan su tolerancia escrita al lado.
/// </summary>
public static class GeneralTolerance
{
    // Límites superiores de los rangos de la tabla 1 (mm): 0,5–3, 3–6, 6–30, 30–120, 120–400, 400–1000, 1000–2000, 2000–4000.
    private static readonly double[] LinearRanges = [3, 6, 30, 120, 400, 1000, 2000, 4000];
    private static readonly Dictionary<char, double[]> Linear = new()
    {
        ['f'] = [0.05, 0.05, 0.1, 0.15, 0.2, 0.3, 0.5, double.NaN],
        ['m'] = [0.1, 0.1, 0.2, 0.3, 0.5, 0.8, 1.2, 2],
        ['c'] = [0.2, 0.3, 0.5, 0.8, 1.2, 2, 3, 4],
        ['v'] = [double.NaN, 0.5, 1, 1.5, 2.5, 4, 6, 8],
    };

    // Tabla 2, radios exteriores y alturas de chaflán: 0,5–3, 3–6, más de 6.
    private static readonly double[] RadiusRanges = [3, 6, double.MaxValue];
    private static readonly Dictionary<char, double[]> Radius = new()
    {
        ['f'] = [0.2, 0.5, 1], ['m'] = [0.2, 0.5, 1], ['c'] = [0.4, 1, 2], ['v'] = [0.4, 1, 2],
    };

    // Tabla 3, ángulos según el lado corto (mm): hasta 10, 10–50, 50–120, 120–400, más de 400; en minutos de arco.
    private static readonly double[] AngleRanges = [10, 50, 120, 400, double.MaxValue];
    private static readonly Dictionary<char, double[]> Angle = new()
    {
        ['f'] = [60, 30, 20, 10, 5], ['m'] = [60, 30, 20, 10, 5], ['c'] = [90, 60, 30, 15, 10], ['v'] = [180, 120, 60, 30, 20],
    };

    /// <summary>La clase de «ISO 2768-m», «ISO 2768-mK» o «m»; null si no se reconoce.</summary>
    public static char? ClassOf(string? designation)
    {
        if (string.IsNullOrWhiteSpace(designation)) return null;
        // «ISO 2768-m», «ISO 2768-mK» o la letra sola; la segunda letra, si va, es la clase geométrica de ISO 2768-2 (H, K o L).
        const string Prefix = "ISO 2768-";
        string s = designation.Trim();
        string tail = s.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) ? s[Prefix.Length..] : s;
        if (tail.Length is not (1 or 2) || !Linear.ContainsKey(char.ToLowerInvariant(tail[0]))) return null;
        if (tail.Length == 2 && char.ToUpperInvariant(tail[1]) is not ('H' or 'K' or 'L')) return null;
        return char.ToLowerInvariant(tail[0]);
    }

    /// <summary>±t (mm) de una medida lineal; NaN si la clase no la cubre (f por encima de 2 m, v por debajo de 3 mm, o menos de 0,5 mm).</summary>
    public static double LinearLimit(char cls, double nominal) => Lookup(Linear, LinearRanges, cls, nominal, 0.5);

    /// <summary>±t (mm) de un radio exterior o una altura de chaflán.</summary>
    public static double RadiusLimit(char cls, double nominal) => Lookup(Radius, RadiusRanges, cls, nominal, 0.5);

    /// <summary>±t en minutos de arco de un ángulo, según el largo del lado corto (mm).</summary>
    public static double AngleLimitMinutes(char cls, double shorterSide) => Lookup(Angle, AngleRanges, cls, shorterSide, 0);

    private static double Lookup(Dictionary<char, double[]> table, double[] ranges, char cls, double size, double min)
    {
        if (!table.TryGetValue(cls, out var row) || size < min) return double.NaN;
        for (int i = 0; i < ranges.Length; i++) if (size <= ranges[i]) return row[i];
        return double.NaN;
    }

    /// <summary>El cuadro de la tolerancia general que va encima del cajetín: «ISO 2768-m: ±0,1 (0,5–6) ±0,2 (6–30) …».</summary>
    public static string Summary(char cls)
    {
        var es = SpanishNumbers.Culture;
        var parts = new List<string>();
        double lo = 0.5;
        for (int i = 0; i < 5; i++)
        {
            double t = LinearLimit(cls, LinearRanges[i]);
            if (!double.IsNaN(t)) parts.Add(string.Create(es, $"±{t:0.##} ({lo:0.#}–{LinearRanges[i]:0})"));
            lo = LinearRanges[i];
        }
        return string.Join("  ", parts);
    }
}

/// <summary>
/// Límites y ajustes de ISO 286-1/-2 para medidas hasta 500 mm: grados IT5 a IT11, agujeros H y ejes f, g, h, js, k, m, n y p.
/// Las desviaciones salen de las tablas de la norma (µm), no de las fórmulas, porque la norma redondea.
/// </summary>
public static class Fits
{
    // Límite superior de cada escalón principal (mm): hasta 3, 3–6, 6–10, 10–18, 18–30, 30–50, 50–80, 80–120, 120–180, 180–250, 250–315, 315–400, 400–500.
    private static readonly double[] Steps = [3, 6, 10, 18, 30, 50, 80, 120, 180, 250, 315, 400, 500];

    // ISO 286-1, tabla 1 (µm).
    private static readonly Dictionary<int, int[]> It = new()
    {
        [5] = [4, 5, 6, 8, 9, 11, 13, 15, 18, 20, 23, 25, 27],
        [6] = [6, 8, 9, 11, 13, 16, 19, 22, 25, 29, 32, 36, 40],
        [7] = [10, 12, 15, 18, 21, 25, 30, 35, 40, 46, 52, 57, 63],
        [8] = [14, 18, 22, 27, 33, 39, 46, 54, 63, 72, 81, 89, 97],
        [9] = [25, 30, 36, 43, 52, 62, 74, 87, 100, 115, 130, 140, 155],
        [10] = [40, 48, 58, 70, 84, 100, 120, 140, 160, 185, 210, 230, 250],
        [11] = [60, 75, 90, 110, 130, 160, 190, 220, 250, 290, 320, 360, 400],
    };

    // ISO 286-1, tablas 2 y 3: desviación fundamental de los ejes (µm); es para f, g y h, ei para k, m, n y p.
    private static readonly Dictionary<char, int[]> Shaft = new()
    {
        ['f'] = [-6, -10, -13, -16, -20, -25, -30, -36, -43, -50, -56, -62, -68],
        ['g'] = [-2, -4, -5, -6, -7, -9, -10, -12, -14, -15, -17, -18, -20],
        ['h'] = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        ['k'] = [0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 4, 4, 5],
        ['m'] = [2, 4, 6, 7, 8, 9, 11, 13, 15, 17, 20, 21, 23],
        ['n'] = [4, 8, 10, 12, 15, 17, 20, 23, 27, 31, 34, 37, 40],
        ['p'] = [6, 12, 15, 18, 22, 26, 32, 37, 43, 50, 56, 62, 68],
    };

    /// <summary>Ancho de la tolerancia IT (µm) de un grado y una medida.</summary>
    public static int Grade(int grade, double nominal)
    {
        if (!It.TryGetValue(grade, out var row)) throw new ArgumentOutOfRangeException(nameof(grade), "Grados IT5 a IT11.");
        return row[Step(nominal)];
    }

    private static int Step(double nominal)
    {
        if (!(nominal > 0) || nominal > 500) throw new ArgumentOutOfRangeException(nameof(nominal), "ISO 286 aquí cubre de 0 a 500 mm.");
        for (int i = 0; i < Steps.Length; i++) if (nominal <= Steps[i]) return i;
        return Steps.Length - 1;
    }

    /// <summary>Desviaciones superior e inferior (mm) de «H7», «k6», «js6»…; null si la letra o el grado no están en la tabla.</summary>
    public static (double Upper, double Lower)? Deviations(string zone, double nominal)
    {
        ArgumentNullException.ThrowIfNull(zone);
        string z = zone.Trim();
        bool js = z.StartsWith("js", StringComparison.OrdinalIgnoreCase) || z.StartsWith("JS", StringComparison.Ordinal);
        int letters = js ? 2 : 1;
        if (z.Length <= letters || !int.TryParse(z[letters..], NumberStyles.None, CultureInfo.InvariantCulture, out int grade) || !It.ContainsKey(grade)) return null;
        if (!(nominal > 0) || nominal > 500) return null;
        double it = Grade(grade, nominal) / 1000.0;
        char letter = z[0];
        if (js) return (it / 2, -it / 2);
        if (letter == 'H') return (it, 0);
        if (!Shaft.TryGetValue(letter, out var row)) return null;
        double fd = row[Step(nominal)] / 1000.0;
        // k: la desviación de la tabla vale solo de IT4 a IT7; en los demás grados es 0.
        if (letter == 'k' && grade > 7) fd = 0;
        return letter is 'f' or 'g' or 'h' ? (fd, fd - it) : (fd + it, fd);
    }

    /// <summary>Juego máximo y mínimo (mm; negativo = apriete) del ajuste «H7/k6» en la medida dada.</summary>
    public static (double MaxClearance, double MinClearance)? Fit(string fit, double nominal)
    {
        ArgumentNullException.ThrowIfNull(fit);
        var parts = fit.Split('/');
        if (parts.Length != 2 || Deviations(parts[0], nominal) is not { } hole || Deviations(parts[1], nominal) is not { } shaft) return null;
        return (hole.Upper - shaft.Lower, hole.Lower - shaft.Upper);
    }
}

/// <summary>Cómo se escribe una tolerancia junto a la cota (ISO 129-1 e ISO 14405-1), con coma decimal.</summary>
public static class ToleranceText
{
    private static readonly CultureInfo Es = SpanishNumbers.Culture;

    /// <summary>
    /// El texto que sigue al valor: «±0,1», «+0,1/-0,05», «H7 (+0,015/0)». Null o vacío: nada (manda la general). Lanza FormatException
    /// si no se entiende.
    /// </summary>
    public static string Format(string? tolerance, double nominal)
    {
        if (string.IsNullOrWhiteSpace(tolerance)) return "";
        string t = tolerance.Trim().Replace(',', '.');
        if (t.StartsWith('±') && double.TryParse(t[1..], NumberStyles.Float, CultureInfo.InvariantCulture, out double sym) && double.IsFinite(sym))
            return "±" + Num(Math.Abs(sym));
        var parts = t.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double up)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lo) && double.IsFinite(up) && double.IsFinite(lo) && up >= lo)
            return Signed(up) + "/" + Signed(lo);
        if (Fits.Deviations(t, nominal) is { } d) return $"{t} ({Signed(d.Upper)}/{Signed(d.Lower)})";
        // El ajuste completo (agujero/eje), como lo da Fits.Fit: las desviaciones de cada zona.
        if (parts.Length == 2 && Fits.Deviations(parts[0].Trim(), nominal) is { } hole && Fits.Deviations(parts[1].Trim(), nominal) is { } shaft)
            return $"{parts[0].Trim()}/{parts[1].Trim()} ({Signed(hole.Upper)}/{Signed(hole.Lower)} / {Signed(shaft.Upper)}/{Signed(shaft.Lower)})";
        throw new FormatException($"Tolerancia «{tolerance}»: escriba ±0,1, +0,1/-0,05 o un ajuste ISO 286 como H7, k6 o H7/k6.");
    }

    public static bool IsValid(string? tolerance, double nominal)
    {
        try
        {
            Format(tolerance, nominal);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Signed(double v) => v == 0 ? "0" : (v > 0 ? "+" : "-") + Num(Math.Abs(v));

    private static string Num(double v) => v.ToString("0.###", Es);
}
