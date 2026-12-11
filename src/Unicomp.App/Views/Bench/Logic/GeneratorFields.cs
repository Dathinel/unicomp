// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Circuit;

namespace Unicomp.App.Views.Bench.Logic;

/// <summary>Campos del generador de señales del banco según la forma, sin WinUI para poder probarlo.</summary>
public static class GeneratorFields
{
    /// <summary>Las formas en el orden del desplegable, con su nombre.</summary>
    public static IReadOnlyList<(SignalShape Shape, string Name)> Shapes { get; } =
    [
        (SignalShape.Dc, "Continua"), (SignalShape.Sine, "Seno"), (SignalShape.Square, "Cuadrada"),
        (SignalShape.Triangle, "Triangular"), (SignalShape.Pulse, "Pulso"), (SignalShape.File, "Archivo"),
    ];

    /// <summary>Qué campos tienen sentido con esa forma: la continua solo usa el offset y el archivo solo su tabla.</summary>
    public static (bool Amplitude, bool Offset, bool Frequency, bool Duty, bool File) Uses(SignalShape shape) => shape switch
    {
        SignalShape.Dc => (false, true, false, false, false),
        SignalShape.File => (false, false, false, false, true),
        SignalShape.Square or SignalShape.Pulse => (true, true, true, true, false),
        _ => (true, true, true, false, false),
    };

    /// <summary>La señal con los campos del panel; el ciclo llega en %.</summary>
    public static SignalSpec Build(SignalShape shape, double amplitude, double offset, double frequency, double dutyPercent, string? table) =>
        new(shape, Finite(amplitude), Finite(offset), Math.Max(0, Finite(frequency)), Math.Clamp(Finite(dutyPercent) / 100, 0, 1), Table: shape == SignalShape.File ? table : null);

    /// <summary>La señal de una fuente que nunca la tuvo: continua a su tensión de catálogo.</summary>
    public static SignalSpec Default(double volts) => new(SignalShape.Dc, Offset: volts);

    /// <summary>«3412 puntos · 0,500 s» de una tabla de archivo; vacío sin tabla.</summary>
    public static string FileSummary(SignalSpec signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        var points = signal.Points();
        if (points.Length == 0) return "Sin archivo: «Cargar…» lee dos columnas, tiempo (s) y tensión (V).";
        double span = points[^1].Time - points[0].Time;
        return $"{points.Length.ToString(CultureInfo.InvariantCulture)} puntos · {span.ToString("0.000", CultureInfo.InvariantCulture).Replace('.', ',')} s";
    }

    /// <summary>La pestaña del banco con la fuente que se edita: «Generador · V1 seno ±2 V 50 Hz».</summary>
    public static string Tab(string? reference, SignalSpec? signal) =>
        reference is null ? "Generador" : $"Generador · {reference}{(signal is null ? "" : " " + signal.Label())}";

    private static double Finite(double value) => double.IsFinite(value) ? value : 0;
}
