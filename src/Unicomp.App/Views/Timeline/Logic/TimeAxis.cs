// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Rodaje.Core.Timing;

namespace Unicomp.App.Views.Timeline.Logic;

/// <summary>El eje del tiempo de la hoja de claves y de Curvas: qué tick cae en qué píxel, el zoom y las marcas de la regla.</summary>
internal sealed class TimeAxis
{
    public const double MinTicksPerPixel = Time.TicksPerSecond / 4000.0;
    public const double MaxTicksPerPixel = Time.TicksPerSecond * 20.0;

    /// <summary>El tick que cae en el borde izquierdo.</summary>
    public double StartTicks { get; private set; }

    /// <summary>Ticks de Rodaje por píxel: 7 056 000 son 100 píxeles por segundo.</summary>
    public double TicksPerPixel { get; private set; } = Time.TicksPerSecond / 100.0;

    /// <summary>Ticks de Rodaje de un cuadro de esa tasa (con decimales: 23 543 520 a 29,97 fps; exacto en las tasas de Rodaje).</summary>
    public static double TicksPerFrame(Rational rate) => (double)Time.TicksPerSecond * rate.Den / rate.Num;

    public double X(long ticks) => (ticks - StartTicks) / TicksPerPixel;

    public long Ticks(double x) => (long)Math.Round(StartTicks + x * TicksPerPixel);

    /// <summary>Acerca (<paramref name="factor"/> &gt; 1) o aleja dejando quieto el tick que está bajo <paramref name="x"/>.</summary>
    public void ZoomAt(double x, double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0) return;
        double anchor = StartTicks + x * TicksPerPixel;
        TicksPerPixel = Math.Clamp(TicksPerPixel / factor, MinTicksPerPixel, MaxTicksPerPixel);
        StartTicks = anchor - x * TicksPerPixel;
    }

    public void Pan(double pixels) => StartTicks += pixels * TicksPerPixel;

    /// <summary>Encaja el tramo en el ancho con un margen a cada lado (Inicio).</summary>
    public void Fit(long start, long end, double width, double margin = 24)
    {
        double usable = Math.Max(40, width - 2 * margin);
        TicksPerPixel = Math.Clamp((end - start) / usable, MinTicksPerPixel, MaxTicksPerPixel);
        StartTicks = start - margin * TicksPerPixel;
    }

    /// <summary>El cuadro más cercano a ese tick (la regla y el cabezal se pegan a los cuadros).</summary>
    public static long NearestFrameTicks(long ticks, Rational rate)
    {
        long frame = new Time(ticks).ToFrames(rate);
        long a = Time.FromFrames(frame, rate).Ticks, b = Time.FromFrames(frame + 1, rate).Ticks;
        return ticks - a <= b - ticks ? a : b;
    }

    /// <summary>La separación de las marcas gordas de la regla en segundos: 1, 2, 5 por décadas, con al menos <paramref name="minPixels"/> píxeles entre ellas.</summary>
    public double RulerStepSeconds(double minPixels = 72)
    {
        double wanted = minPixels * TicksPerPixel / Time.TicksPerSecond;
        double decade = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-6, wanted))));
        foreach (double m in new[] { 1, 2, 5, 10 })
            if (decade * m >= wanted) return decade * m;
        return decade * 10;
    }

    /// <summary>Las marcas de la regla visibles entre dos píxeles: el tick y el texto («0,5 s», «1 s»).</summary>
    public IEnumerable<(long Ticks, string Label)> RulerMarks(double width)
    {
        double step = RulerStepSeconds();
        long stepTicks = (long)Math.Round(step * Time.TicksPerSecond);
        long first = (long)Math.Floor(StartTicks / stepTicks) * stepTicks;
        for (long t = first; X(t) <= width; t += stepTicks)
            if (X(t) >= -1) yield return (t, Label(t / (double)Time.TicksPerSecond, step));
    }

    public static string Label(double seconds, double step)
    {
        int decimals = step >= 1 ? 0 : step >= 0.1 ? 1 : 2;
        return seconds.ToString("0." + new string('#', decimals), CultureInfo.InvariantCulture).Replace('.', ',') + " s";
    }
}

/// <summary>El eje de los valores de Curvas: arriba el valor mayor.</summary>
internal sealed class ValueAxis
{
    public double Min { get; private set; } = -1;
    public double Max { get; private set; } = 1;
    public double Height { get; set; } = 100;

    public double Y(double value) => Height - (value - Min) / (Max - Min) * Height;

    public double Value(double y) => Min + (Height - y) / Height * (Max - Min);

    /// <summary>Encaja los valores con un 10 % de margen; sin valores o todos iguales, un rango de ±1 alrededor.</summary>
    public void Fit(IReadOnlyCollection<double> values)
    {
        var finite = values.Where(double.IsFinite).ToList();
        if (finite.Count == 0) { (Min, Max) = (-1, 1); return; }
        double lo = finite.Min(), hi = finite.Max();
        if (hi - lo < 1e-9) { lo -= 1; hi += 1; }
        double pad = (hi - lo) * 0.1;
        (Min, Max) = (lo - pad, hi + pad);
    }

    public void ZoomAt(double y, double factor)
    {
        if (!double.IsFinite(factor) || factor <= 0) return;
        double anchor = Value(y), t = (anchor - Min) / (Max - Min);
        double span = Math.Clamp((Max - Min) / factor, 1e-6, 1e9);
        (Min, Max) = (anchor - t * span, anchor + (1 - t) * span);
    }

    public void Pan(double pixels)
    {
        double delta = pixels / Height * (Max - Min);
        (Min, Max) = (Min + delta, Max + delta);
    }

    /// <summary>Un paso «redondo» entre líneas de la rejilla (1, 2, 5 por décadas) con al menos <paramref name="minPixels"/> entre ellas.</summary>
    public double GridStep(double minPixels = 28)
    {
        double wanted = minPixels / Height * (Max - Min);
        double decade = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-9, wanted))));
        foreach (double m in new[] { 1, 2, 5, 10 })
            if (decade * m >= wanted) return decade * m;
        return decade * 10;
    }
}
