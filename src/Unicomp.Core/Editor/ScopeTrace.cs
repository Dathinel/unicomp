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
        if (buffer.Count < 10 || dtSeconds <= 0) return null;
        double min = double.MaxValue, max = double.MinValue;
        for (int i = 0; i < buffer.Count; i++)
        {
            double v = buffer[channel, i];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        double amplitude = max - min;
        if (amplitude < 1e-9) return null;
        double mid = (max + min) / 2;
        double hyst = amplitude * 0.1;

        // Estado: armado cuando la señal está por debajo de mid-histéresis; un cruce cuenta al superar mid+histéresis.
        bool armed = buffer[channel, 0] < mid - hyst;
        int crossings = 0;
        double firstCross = -1, lastCross = -1;
        for (int i = 1; i < buffer.Count; i++)
        {
            double v = buffer[channel, i];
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
        if (buffer.Count == 0 || count <= 0) return null;
        int n = Math.Min(count, buffer.Count);
        double min = double.MaxValue, max = double.MinValue;
        for (int i = buffer.Count - n; i < buffer.Count; i++)
        {
            double v = buffer[channel, i];
            if (v < min) min = v;
            if (v > max) max = v;
        }

        return (min, max);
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
    public static string Csv(ScopeBuffer buffer, double dtSeconds)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        var sb = new StringBuilder();
        sb.AppendLine("t (s);Canal 1 (V);Canal 2 (V)");
        for (int i = 0; i < buffer.Count; i++)
        {
            sb.Append((i * dtSeconds).ToString("0.######", CultureInfo.InvariantCulture)).Append(';')
              .Append(buffer[0, i].ToString("0.######", CultureInfo.InvariantCulture)).Append(';')
              .AppendLine(buffer[1, i].ToString("0.######", CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }
}
