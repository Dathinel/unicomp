// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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

/// <summary>Seno como SIN de SPICE: hasta <paramref name="delay"/> reposa en su valor de fase inicial y desde ahí oscila.</summary>
public sealed class Sine(double amplitude, double frequency, double offset = 0, double phaseDegrees = 0, double delay = 0) : Waveform
{
    public double Amplitude => amplitude;
    public double Frequency => frequency;
    public double Offset => offset;
    public double PhaseDegrees => phaseDegrees;
    public double Delay => delay;
    public override double Value(double t) => offset + amplitude * Math.Sin(2 * Math.PI * frequency * Math.Max(t - delay, 0) + phaseDegrees * Math.PI / 180);
}

/// <summary>Pulso periódico con flancos lineales, como PULSE de SPICE.</summary>
public sealed class Pulse(double low, double high, double period, double width, double delay = 0, double rise = 0, double fall = 0) : Waveform
{
    public double Low => low;
    public double High => high;
    public double Period => period;
    public double Width => width;
    public double Delay => delay;
    public double Rise => rise;
    public double Fall => fall;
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

/// <summary>Lineal a trozos: puntos (t, v) ordenados por tiempo; constante fuera del rango. Búsqueda binaria: una onda de archivo trae miles de puntos y se evalúa en cada paso.</summary>
public sealed class Piecewise((double Time, double Value)[] points) : Waveform
{
    public IReadOnlyList<(double Time, double Value)> Points => points;

    public override double Value(double t)
    {
        if (points.Length == 0) return 0;
        if (t <= points[0].Time) return points[0].Value;
        if (t > points[^1].Time) return points[^1].Value;
        int lo = 0, hi = points.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >>> 1;
            if (points[mid].Time < t) lo = mid; else hi = mid;
        }
        var (t0, v0) = points[lo];
        var (t1, v1) = points[hi];
        return t1 == t0 ? v1 : v0 + (v1 - v0) * (t - t0) / (t1 - t0);
    }
}
