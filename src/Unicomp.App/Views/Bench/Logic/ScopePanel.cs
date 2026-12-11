// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Editor;

namespace Unicomp.App.Views.Bench.Logic;

/// <summary>Textos y cuentas del osciloscopio del banco (tabla de medidas, cursores, ventana), sin WinUI para poder probarlo.</summary>
public static class ScopePanel
{
    /// <summary>Lo que se mide de cada canal: los últimos 0,5 s de traza (57 ciclos a 113,7 Hz), no solo lo que cabe en pantalla.</summary>
    public const double MeasureSeconds = 0.5;

    /// <summary>Filas de la tabla de medidas, en su orden.</summary>
    public static IReadOnlyList<string> Rows { get; } =
        ["Frecuencia", "Periodo", "Ancho alto", "Ancho bajo", "Ciclo", "Vpp", "Vmín", "Vmáx", "Vmedio", "Vrms"];

    /// <summary>Una celda por fila de <see cref="Rows"/>: cuatro dígitos con prefijo, «—» si la señal no tiene ciclos completos o no hay traza.</summary>
    public static IReadOnlyList<string> Column(ScopeMeasures? m) => m is null
        ? [.. Rows.Select(_ => MeterReading.NoReading)]
        : [Text(m.FrequencyHz, "Hz"), Text(m.PeriodSeconds, "s"), Text(m.HighSeconds, "s"), Text(m.LowSeconds, "s"), Percent(m.Duty),
           Text(m.Vpp, "V"), Text(m.Vmin, "V"), Text(m.Vmax, "V"), Text(m.Vmean, "V"), Text(m.Vrms, "V")];

    /// <summary>Muestras del final de la traza que entran en la medida.</summary>
    public static int MeasureCount(int available, double dtSeconds) => Math.Min(available, Math.Max(10, (int)Math.Round(MeasureSeconds / dtSeconds)));

    /// <summary>Las medidas de los últimos <see cref="MeasureSeconds"/> de un canal.</summary>
    public static ScopeMeasures? Measure(double[] samples, double dtSeconds)
    {
        ArgumentNullException.ThrowIfNull(samples);
        int n = MeasureCount(samples.Length, dtSeconds);
        return n < 10 ? null : ScopeTrace.Measure(samples[^n..], dtSeconds);
    }

    /// <summary>«Δt = 8,795 ms · 1/Δt = 113,7 Hz · ΔV = 3,208 V».</summary>
    public static string Cursors(ScopeCursors c) =>
        $"Δt = {MeterReading.Format(Math.Abs(c.DeltaT), "s")} · 1/Δt = {Text(c.FrequencyHz, "Hz")} · ΔV = {MeterReading.Format(c.DeltaV, "V")}";

    /// <summary>Un cursor: «C1: t = 2,000 ms · 3,284 V».</summary>
    public static string Cursor(int index, double t, double volts) => $"C{index}: t = {MeterReading.Format(t, "s")} · {MeterReading.Format(volts, "V")}";

    /// <summary>La pestaña del banco con la frecuencia del primer canal que la tenga: «Osciloscopio · CH1 113,7 Hz».</summary>
    public static string Tab(IReadOnlyList<(int Channel, ScopeMeasures? Measures)> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        foreach (var (channel, m) in channels)
            if (m?.FrequencyHz is { } hz) return $"Osciloscopio · CH{channel + 1} {MeterReading.Format(hz, "Hz")}";
        return "Osciloscopio";
    }

    /// <summary>Inicio de la ventana visible de <paramref name="window"/> muestras: el último disparo que la deja entera, o la cola si no dispara.</summary>
    public static int WindowStart(double[]? trigger, ScopeEdge edge, double level, int length, int window)
    {
        int free = Math.Max(0, length - window);
        return trigger is { Length: > 0 } t && ScopeTrace.Trigger(t, edge, level, window) is { } i ? Math.Min(i, free) : free;
    }

    private static string Text(double? value, string unit) => value is { } v && double.IsFinite(v) ? MeterReading.Format(v, unit) : MeterReading.NoReading;

    private static string Percent(double? fraction) =>
        fraction is { } f && double.IsFinite(f) ? (f * 100).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " %" : MeterReading.NoReading;
}
