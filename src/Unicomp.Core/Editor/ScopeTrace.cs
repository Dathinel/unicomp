// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Editor;

public enum ScopeEdge { Rising, Falling }

/// <summary>Medidas de un canal del osciloscopio. Las de tiempo son null si no hay un ciclo completo; Duty es la parte del periodo en alto (0..1). Vmean y Vrms se toman sobre ciclos enteros cuando los hay.</summary>
public sealed record ScopeMeasures(double Vmax, double Vmin, double Vmean, double Vrms, double? FrequencyHz, double? HighSeconds, double? LowSeconds)
{
    public double Vpp => Vmax - Vmin;
    public double? PeriodSeconds => 1 / FrequencyHz;
    public double? Duty => HighSeconds * FrequencyHz;
    /// <summary>Valor eficaz de la parte alterna (lo que lee un multímetro en V~), de las desviaciones respecto a la media: restar los cuadrados deja el residuo del redondeo sobre una continua.</summary>
    public double VrmsAc { get; init; }
}

/// <summary>Disparo del osciloscopio: canal, flanco y nivel.</summary>
public sealed record ScopeTrigger(int Channel, ScopeEdge Edge, double Level);

/// <summary>Dos cursores de tiempo (s) y dos de tensión (V) con sus diferencias.</summary>
public readonly record struct ScopeCursors(double T1, double T2, double V1, double V2)
{
    public double DeltaT => T2 - T1;
    public double DeltaV => V2 - V1;
    /// <summary>1/Δt: la frecuencia de lo que cabe entre los dos cursores de tiempo.</summary>
    public double? FrequencyHz => DeltaT != 0 ? 1 / Math.Abs(DeltaT) : null;
}

/// <summary>
/// Lectura de la traza del osciloscopio (D2): medidas por canal (frecuencia, anchos, ciclo de trabajo, niveles) por cruces del
/// nivel medio con histéresis, disparo, lectura de cursores, rango y autoescala para la vista, y volcado CSV.
/// </summary>
public static class ScopeTrace
{
    /// <summary>Frecuencia en Hz estimada por cruces ascendentes del nivel medio; null si no hay ciclo completo medible o la señal es plana.</summary>
    public static double? FrequencyHz(ScopeBuffer buffer, int channel, double dtSeconds)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return FrequencyHz(buffer.Snapshot(channel), dtSeconds);
    }

    /// <summary>La misma lectura sobre una instantánea coherente del canal.</summary>
    public static double? FrequencyHz(double[] samples, double dtSeconds)
    {
        ArgumentNullException.ThrowIfNull(samples);
        return samples.Length < 10 ? null : Measure(samples, dtSeconds)?.FrequencyHz;
    }

    /// <summary>
    /// Todas las medidas de un canal. Los niveles alto y bajo descartan el 1 % de muestras de cada extremo, así que un pico suelto
    /// (el rebasamiento de un flanco) no mueve el umbral; y una muestra suelta que se sale de esos niveles y vuelve tampoco se cuenta
    /// como pulso. Un pulso de una sola muestra dentro de los niveles sí es un pulso. El instante de cada flanco se interpola en el cruce del nivel medio.
    /// </summary>
    public static ScopeMeasures? Measure(double[] samples, double dtSeconds)
    {
        ArgumentNullException.ThrowIfNull(samples);
        int n = samples.Length;
        if (n == 0 || dtSeconds <= 0) return null;
        var sorted = (double[])samples.Clone();
        Array.Sort(sorted);
        double min = sorted[0], max = sorted[^1], lo = sorted[n / 100], hi = sorted[n - 1 - n / 100];
        // Pulsos más estrechos que el 1 % del tiempo: los extremos recortados se quedan en la base; entonces mandan el mínimo y el máximo.
        if (hi - lo < 0.1 * (max - min)) (lo, hi) = (min, max);
        double mid = (lo + hi) / 2, hyst = 0.1 * (hi - lo);
        var rises = new List<double>();
        var falls = new List<double>();
        if (hi - lo >= 1e-9)
        {
            bool high = samples[0] > mid;
            double cross = 0;
            for (int i = 1; i < n; i++)
            {
                double a = samples[i - 1], b = samples[i];
                // Recortadas a los niveles: el rebasamiento de un flanco no adelanta su cruce.
                double ca = Math.Clamp(a, lo, hi), cb = Math.Clamp(b, lo, hi);
                if ((ca <= mid) != (cb <= mid)) cross = (i - 1 + (mid - ca) / (cb - ca)) * dtSeconds;
                bool beyond = high ? b < mid - hyst : b > mid + hyst, spike = high ? b < lo - hyst : b > hi + hyst;
                if (!beyond || (spike && i + 1 < n && (high ? samples[i + 1] >= mid - hyst : samples[i + 1] <= mid + hyst))) continue;
                high = !high;
                (high ? rises : falls).Add(cross);
            }
        }

        var edges = rises.Count >= falls.Count ? rises : falls;
        double? hz = edges.Count >= 2 ? (edges.Count - 1) / (edges[^1] - edges[0]) : null;
        // Media y eficaz sobre ciclos enteros si los hay: sobre una ventana cualquiera dependen de dónde corte.
        int from = 0, to = n;
        if (hz is not null) (from, to) = ((int)Math.Ceiling(edges[0] / dtSeconds), (int)Math.Ceiling(edges[^1] / dtSeconds));
        double sum = 0, squares = 0;
        for (int i = from; i < to; i++) { sum += samples[i]; squares += samples[i] * samples[i]; }
        double mean = sum / (to - from), deviations = 0;
        for (int i = from; i < to; i++) deviations += (samples[i] - mean) * (samples[i] - mean);
        return new ScopeMeasures(max, min, mean, Math.Sqrt(squares / (to - from)), hz, Width(rises, falls), Width(falls, rises)) { VrmsAc = Math.Sqrt(deviations / (to - from)) };
    }

    /// <summary>La misma lectura sobre el canal de un búfer.</summary>
    public static ScopeMeasures? Measure(ScopeBuffer buffer, int channel, double dtSeconds)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return Measure(buffer.Snapshot(channel), dtSeconds);
    }

    /// <summary>Tiempo medio entre cada flanco de <paramref name="starts"/> y el siguiente de <paramref name="ends"/>; null si no hay ninguna pareja.</summary>
    private static double? Width(List<double> starts, List<double> ends)
    {
        double total = 0;
        int count = 0, e = 0;
        foreach (double start in starts)
        {
            while (e < ends.Count && ends[e] <= start) e++;
            if (e == ends.Count) break;
            total += ends[e] - start;
            count++;
        }
        return count > 0 ? total / count : null;
    }

    /// <summary>
    /// Disparo: índice de la muestra donde empieza la ventana de <paramref name="window"/> muestras, en el último cruce del nivel con ese
    /// flanco que deja la ventana entera detrás; null si la señal no cruza (la vista corre libre con la última ventana).
    /// </summary>
    public static int? Trigger(double[] samples, ScopeEdge edge, double level, int window)
    {
        ArgumentNullException.ThrowIfNull(samples);
        for (int i = samples.Length - Math.Max(window, 1); i >= 1; i--)
        {
            double a = samples[i - 1], b = samples[i];
            if (edge == ScopeEdge.Rising ? a < level && b >= level : a > level && b <= level) return i;
        }
        return null;
    }

    /// <summary>El mismo disparo sobre el canal que elige <paramref name="trigger"/>.</summary>
    public static int? Trigger(ScopeBuffer buffer, ScopeTrigger trigger, int window)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(trigger);
        return Trigger(buffer.Snapshot(trigger.Channel), trigger.Edge, trigger.Level, window);
    }

    /// <summary>Tensión del canal en el instante t (s desde la primera muestra), interpolada; null fuera de la traza. Es lo que lee un cursor de tiempo.</summary>
    public static double? ValueAt(double[] samples, double dtSeconds, double t)
    {
        ArgumentNullException.ThrowIfNull(samples);
        double x = t / dtSeconds;
        if (samples.Length == 0 || dtSeconds <= 0 || x < 0 || x > samples.Length - 1) return null;
        int i = Math.Min((int)x, samples.Length - 2);
        return samples.Length == 1 ? samples[0] : samples[i] + (samples[i + 1] - samples[i]) * (x - i);
    }

    /// <summary>Mínimo y máximo del canal en la ventana visible (últimos <paramref name="count"/> muestras).</summary>
    public static (double Min, double Max)? Range(ScopeBuffer buffer, int channel, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return Range(buffer.Snapshot(channel), count);
    }

    /// <summary>La misma lectura sobre una instantánea coherente del canal.</summary>
    public static (double Min, double Max)? Range(double[] samples, int count)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Length == 0 || count <= 0) return null;
        double min = double.MaxValue, max = double.MinValue;
        for (int i = Math.Max(0, samples.Length - count); i < samples.Length; i++)
        {
            double v = samples[i];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        return (min, max);
    }

    /// <summary>
    /// Diezmado por min/max para dibujar la traza (D2, revisión de bloque): cada grupo de <paramref name="stride"/>
    /// muestras aporta su mínimo y su máximo. Diezmar por pasos convertiría un seno rápido en una recta (alias).
    /// </summary>
    public static IEnumerable<(double Min, double Max)> MinMax(IReadOnlyList<double> samples, int start, int count, int stride)
    {
        ArgumentNullException.ThrowIfNull(samples);
        int end = Math.Min(samples.Count, start + count);
        for (int i = Math.Max(0, start); i < end; i += Math.Max(1, stride))
        {
            double min = double.MaxValue, max = double.MinValue;
            for (int j = i; j < Math.Min(i + stride, end); j++)
            {
                double v = samples[j];
                if (v < min) min = v;
                if (v > max) max = v;
            }

            yield return (min, max);
        }
    }

    /// <summary>Voltios por división «bonitos» (1-2-5) para que la señal quepa en <paramref name="divisions"/> divisiones.</summary>
    public static double VoltsPerDivision(double min, double max, int divisions = 8)
    {
        double span = Math.Max(max - min, 1e-6);
        double raw = span / divisions;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (double m in new[] { 1.0, 2.0, 5.0, 10.0 })
        {
            if (raw <= m * mag) return m * mag;
        }

        return 10 * mag;
    }

    /// <summary>CSV de tres columnas: t (s) desde la primera muestra, canal 1 (V), canal 2 (V).</summary>
    public static string Csv(ScopeBuffer buffer, double dtSeconds) => Csv(buffer, dtSeconds, [0, 1]);

    /// <summary>CSV con una columna por cada canal pedido (índices del búfer, 0 = canal 1), fotografiados todos en una sola toma.</summary>
    public static string Csv(ScopeBuffer buffer, double dtSeconds, IReadOnlyList<int> channels)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(channels);
        return Csv(buffer.Snapshot(channels), dtSeconds, [.. channels.Select(c => $"Canal {c + 1} (V)")]);
    }

    /// <summary>El mismo volcado sobre las dos instantáneas.</summary>
    public static string Csv(double[] channel1, double[] channel2, double dtSeconds) => Csv([channel1, channel2], dtSeconds, ["Canal 1 (V)", "Canal 2 (V)"]);

    /// <summary>Volcado de cualquier número de canales con sus cabeceras; se corta por el canal más corto.</summary>
    public static string Csv(IReadOnlyList<double[]> channels, double dtSeconds, IReadOnlyList<string> headers)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(headers);
        var sb = new StringBuilder("t (s)");
        foreach (string header in headers) sb.Append(';').Append(header);
        sb.AppendLine();
        int n = channels.Count == 0 ? 0 : channels.Min(c => c.Length);
        for (int i = 0; i < n; i++)
        {
            sb.Append((i * dtSeconds).ToString("0.######", CultureInfo.InvariantCulture));
            foreach (double[] channel in channels) sb.Append(';').Append(channel[i].ToString("0.######", CultureInfo.InvariantCulture));
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
