using System.Globalization;
using System.Text;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Editor;

/// <summary>
/// Lectura de la traza del osciloscopio (D2): frecuencia por cruces ascendentes del nivel medio con histéresis,
/// rango y autoescala para la vista, y volcado CSV de tres columnas (t, canal 1, canal 2).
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
        if (samples.Length < 10 || dtSeconds <= 0) return null;
        double min = double.MaxValue, max = double.MinValue;
        foreach (double v in samples)
        {
            if (v < min) min = v;
            if (v > max) max = v;
        }

        double amplitude = max - min;
        if (amplitude < 1e-9) return null;
        double mid = (max + min) / 2;
        double hyst = amplitude * 0.1;

        // Estado: armado cuando la señal está por debajo de mid-histéresis; un cruce cuenta al superar mid+histéresis.
        bool armed = samples[0] < mid - hyst;
        int crossings = 0;
        double firstCross = -1, lastCross = -1;
        for (int i = 1; i < samples.Length; i++)
        {
            double v = samples[i];
            if (armed && v > mid + hyst)
            {
                armed = false;
                crossings++;
                double t = i * dtSeconds;
                if (firstCross < 0) firstCross = t;
                lastCross = t;
            }
            else if (!armed && v < mid - hyst)
            {
                armed = true;
            }
        }

        if (crossings < 2) return null;
        return (crossings - 1) / (lastCross - firstCross);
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

    /// <summary>CSV de tres columnas: t (s) desde la primera muestra, canal 1 (V), canal 2 (V). Los canales se fotografían aparte: si el hilo avanzó entre ambas, se corta por el más corto.</summary>
    public static string Csv(ScopeBuffer buffer, double dtSeconds) => Csv(buffer.Snapshot(0), buffer.Snapshot(1), dtSeconds);

    /// <summary>El mismo volcado sobre las dos instantáneas.</summary>
    public static string Csv(double[] channel1, double[] channel2, double dtSeconds)
    {
        ArgumentNullException.ThrowIfNull(channel1);
        ArgumentNullException.ThrowIfNull(channel2);
        var sb = new StringBuilder();
        sb.AppendLine("t (s);Canal 1 (V);Canal 2 (V)");
        int n = Math.Min(channel1.Length, channel2.Length);
        for (int i = 0; i < n; i++)
        {
            sb.Append((i * dtSeconds).ToString("0.######", CultureInfo.InvariantCulture)).Append(';')
              .Append(channel1[i].ToString("0.######", CultureInfo.InvariantCulture)).Append(';')
              .AppendLine(channel2[i].ToString("0.######", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }
}
