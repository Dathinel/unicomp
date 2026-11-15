namespace Unicomp.Core.Simulation;

/// <summary>Forma de onda de una fuente independiente.</summary>
public abstract class Waveform
{
    public abstract double Value(double t);
}

public sealed class Dc(double value) : Waveform
{
    public double Level { get; set; } = value;
    public override double Value(double t) => Level;
}

public sealed class Sine(double amplitude, double frequency, double offset = 0, double phaseDegrees = 0) : Waveform
{
    public override double Value(double t) => offset + amplitude * Math.Sin(2 * Math.PI * frequency * t + phaseDegrees * Math.PI / 180);
}

/// <summary>Pulso periódico con flancos lineales, como PULSE de SPICE.</summary>
public sealed class Pulse(double low, double high, double period, double width, double delay = 0, double rise = 0, double fall = 0) : Waveform
{
    public override double Value(double t)
    {
        if (t < delay) return low;
        double u = (t - delay) % period;
        if (u < rise) return rise == 0 ? high : low + (high - low) * u / rise;
        u -= rise;
        if (u < width) return high;
        u -= width;
        if (u < fall) return high - (high - low) * u / fall;
        return low;
    }
}

/// <summary>Lineal a trozos: puntos (t, v) ordenados por tiempo; constante fuera del rango.</summary>
public sealed class Piecewise((double Time, double Value)[] points) : Waveform
{
    public override double Value(double t)
    {
        if (points.Length == 0) return 0;
        if (t <= points[0].Time) return points[0].Value;
        if (t > points[^1].Time) return points[^1].Value;
        // Búsqueda binaria del primer punto con tiempo >= t: una onda de archivo trae miles de puntos y se consulta en cada paso.
        int lo = 0, hi = points.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (points[mid].Time < t) lo = mid; else hi = mid;
        }
        var (t0, v0) = points[lo];
        var (t1, v1) = points[hi];
        return t1 == t0 ? v1 : v0 + (v1 - v0) * (t - t0) / (t1 - t0);
    }
}
