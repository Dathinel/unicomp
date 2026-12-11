// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Mechanics;

/// <summary>Un tramo de la viga entre dos apoyos: dónde, el momento mayor (N·mm) y la flecha mayor (mm, hacia abajo +) con su x.</summary>
public sealed record BeamSpan(double From, double To, double MaxMoment, double MaxDeflection, double DeflectionAt)
{
    public double Length => To - From;
}

/// <summary>La viga resuelta: reacciones en cada apoyo (N, + hacia arriba), los tramos y los voladizos de las puntas.</summary>
public sealed record BeamResult(IReadOnlyList<double> Reactions, IReadOnlyList<BeamSpan> Spans);

/// <summary>
/// Viga continua sobre n apoyos simples (diseno-mecanica.md §5.1: «continua por los tres momentos»), con cargas puntuales (N, + hacia
/// abajo) y una repartida w (N/mm, peso propio). Se resuelve por rigidez con elementos de Hermite entre apoyos y cargas, que es exacto
/// para estas cargas; el momento sale del equilibrio y la flecha, de la interpolación más la solución del tramo con carga repartida.
/// Admite voladizos (apoyos que no están en las puntas). Unidades: N, mm y MPa.
/// </summary>
public static class ContinuousBeam
{
    public static BeamResult Solve(double length, IReadOnlyList<double> supports, IReadOnlyList<(double X, double F)> loads, double w, double ei, int samples = 3651)
    {
        ArgumentNullException.ThrowIfNull(supports);
        ArgumentNullException.ThrowIfNull(loads);
        if (supports.Count < 2) throw new ArgumentException("La viga necesita al menos dos apoyos.", nameof(supports));
        if (length <= 0 || ei <= 0) throw new ArgumentOutOfRangeException(nameof(length), "Largo y EI tienen que ser positivos.");
        // Un apoyo o una carga fuera de la viga no se descartan en silencio: dejarían el sistema sin fijar o perderían carga (lado inseguro).
        foreach (double s in supports)
            if (s < -1e-9 || s > length + 1e-9) throw new ArgumentOutOfRangeException(nameof(supports), s, string.Create(SpanishNumbers.Culture, $"Apoyo en {s:0.#} mm, fuera de la viga (0 a {length:0.#})."));
        foreach (var (x, _) in loads)
            if (x < -1e-9 || x > length + 1e-9) throw new ArgumentOutOfRangeException(nameof(loads), x, string.Create(SpanishNumbers.Culture, $"Carga en {x:0.#} mm, fuera de la viga (0 a {length:0.#})."));
        var sup = supports.Order().ToList();
        // Dos apoyos en el mismo punto son uno solo: contarlos dos veces duplicaría su reacción y el momento.
        for (int i = 1; i < sup.Count; i++)
            if (sup[i] - sup[i - 1] <= 1e-9) throw new ArgumentException(string.Create(SpanishNumbers.Culture, $"Hay dos apoyos en {sup[i]:0.#} mm: quite uno."), nameof(supports));
        var nodes = sup.Concat(loads.Select(l => l.X)).Append(0).Append(length).Where(x => x >= 0 && x <= length)
            .Order().Aggregate(new List<double>(), (acc, x) => { if (acc.Count == 0 || x - acc[^1] > 1e-9) acc.Add(x); return acc; });
        int n = nodes.Count, dof = 2 * n;
        var k = new double[dof, dof];
        var f = new double[dof];
        for (int e = 0; e < n - 1; e++)
        {
            double h = nodes[e + 1] - nodes[e];
            double[,] ke =
            {
                { 12, 6 * h, -12, 6 * h }, { 6 * h, 4 * h * h, -6 * h, 2 * h * h },
                { -12, -6 * h, 12, -6 * h }, { 6 * h, 2 * h * h, -6 * h, 4 * h * h },
            };
            double[] fe = [-w * h / 2, -w * h * h / 12, -w * h / 2, w * h * h / 12];
            for (int i = 0; i < 4; i++)
            {
                f[2 * e + i] += fe[i];
                for (int j = 0; j < 4; j++) k[2 * e + i, 2 * e + j] += ke[i, j] * ei / (h * h * h);
            }
        }

        foreach (var (x, force) in loads)
        {
            int i = nodes.FindIndex(nx => Math.Abs(nx - x) <= 1e-9);
            if (i >= 0) f[2 * i] -= force;
        }

        var fixedDof = sup.Select(s => 2 * nodes.FindIndex(nx => Math.Abs(nx - s) <= 1e-9)).ToHashSet();
        var free = Enumerable.Range(0, dof).Where(d => !fixedDof.Contains(d)).ToList();
        var a = new double[free.Count, free.Count];
        var b = new double[free.Count];
        for (int i = 0; i < free.Count; i++)
        {
            b[i] = f[free[i]];
            for (int j = 0; j < free.Count; j++) a[i, j] = k[free[i], free[j]];
        }

        var x0 = Gauss(a, b);
        var disp = new double[dof];
        for (int i = 0; i < free.Count; i++) disp[free[i]] = x0[i];
        var reactions = sup.Select(s =>
        {
            int d = 2 * nodes.FindIndex(nx => Math.Abs(nx - s) <= 1e-9);
            double r = -f[d];
            for (int j = 0; j < dof; j++) r += k[d, j] * disp[j];
            return r;
        }).ToList();

        double Moment(double x)
        {
            // Sagging +: suma de lo que queda a la izquierda.
            double m = 0;
            for (int i = 0; i < sup.Count; i++) if (sup[i] < x) m += reactions[i] * (x - sup[i]);
            foreach (var (lx, lf) in loads) if (lx < x) m -= lf * (x - lx);
            return m - w * x * x / 2;
        }

        double Deflection(double x)
        {
            int e = Math.Clamp(nodes.FindLastIndex(nx => nx <= x), 0, n - 2);
            double h = nodes[e + 1] - nodes[e], s = (x - nodes[e]) / h;
            double n1 = 1 - 3 * s * s + 2 * s * s * s, n2 = h * (s - 2 * s * s + s * s * s), n3 = 3 * s * s - 2 * s * s * s, n4 = h * (-s * s + s * s * s);
            double up = n1 * disp[2 * e] + n2 * disp[2 * e + 1] + n3 * disp[2 * e + 2] + n4 * disp[2 * e + 3];
            double local = x - nodes[e];
            return -up + w * local * local * (h - local) * (h - local) / (24 * ei);
        }

        var bounds = new List<double> { 0 };
        bounds.AddRange(sup.Where(s => s > 1e-9 && s < length - 1e-9));
        bounds.Add(length);
        var spans = new List<BeamSpan>();
        for (int i = 0; i < bounds.Count - 1; i++)
        {
            double lo = bounds[i], hi = bounds[i + 1], mMax = 0, dMax = 0, at = lo;
            for (int j = 0; j < samples; j++)
            {
                double x = lo + (hi - lo) * j / (samples - 1);
                mMax = Math.Max(mMax, Math.Abs(Moment(x)));
                double d = Math.Abs(Deflection(x));
                if (d > dMax) (dMax, at) = (d, x);
            }

            foreach (var (lx, _) in loads)
                if (lx >= lo && lx <= hi) mMax = Math.Max(mMax, Math.Abs(Moment(lx)));
            spans.Add(new BeamSpan(lo, hi, mMax, dMax, at));
        }

        return new BeamResult(reactions, spans);
    }

    private static double[] Gauss(double[,] a, double[] b)
    {
        int n = b.Length;
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
            if (Math.Abs(a[p, c]) < 1e-300) throw new InvalidOperationException("la viga es un mecanismo: faltan apoyos");
            if (p != c)
            {
                for (int j = 0; j < n; j++) (a[c, j], a[p, j]) = (a[p, j], a[c, j]);
                (b[c], b[p]) = (b[p], b[c]);
            }

            for (int r = c + 1; r < n; r++)
            {
                double q = a[r, c] / a[c, c];
                for (int j = c; j < n; j++) a[r, j] -= q * a[c, j];
                b[r] -= q * b[c];
            }
        }

        var x = new double[n];
        for (int r = n - 1; r >= 0; r--)
        {
            double s = b[r];
            for (int j = r + 1; j < n; j++) s -= a[r, j] * x[j];
            x[r] = s / a[r, r];
        }

        return x;
    }
}
