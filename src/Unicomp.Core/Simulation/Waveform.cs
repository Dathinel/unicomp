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
        for (int i = 1; i < points.Length; i++)
        {
            var (t1, v1) = points[i];
            if (t > t1) continue;
            var (t0, v0) = points[i - 1];
            return t1 == t0 ? v1 : v0 + (v1 - v0) * (t - t0) / (t1 - t0);
        }
        return points[^1].Value;
    }
}
