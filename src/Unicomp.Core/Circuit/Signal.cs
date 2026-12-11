// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Simulation;

namespace Unicomp.Core.Circuit;

public enum SignalShape { Dc, Sine, Square, Triangle, Pulse, File }

/// <summary>
/// Generador de señales como dato del Circuit: la forma de la tensión de una fuente (lo que en Proteus son los generadores DC, SINE,
/// PULSE y FILE). Dc vale Offset; Sine, Square y Triangle oscilan ±Amplitude en torno a Offset; Pulse va de Offset a Offset + Amplitude;
/// Duty (0..1) es la parte del periodo en alto de Square y Pulse. File es lineal a trozos con la tabla de <see cref="Table"/>: el texto
/// de un archivo de dos columnas (tiempo en s, tensión en V), una fila por línea, que viaja dentro de montaje.json;
/// Delay retrasa cualquier forma (el circuito reposa en su primer valor hasta entonces).
/// </summary>
public sealed record SignalSpec(SignalShape Shape, double Amplitude = 0, double Offset = 0, double Frequency = 0, double Duty = 0.5, double Delay = 0, string? Table = null)
{
    /// <summary>Lee un archivo de dos columnas tiempo-tensión (separadas por espacios, tabulador o punto y coma, con punto o coma decimal; o por coma, con punto decimal; se saltan las líneas que no empiezan por número).
    /// La tabla se guarda ya leída (una fila «t v» por punto): viaja en montaje.json y en cada instantánea de deshacer, así que no carga
    /// con la cabecera, los ceros de relleno ni la coma decimal del archivo, y tiene tope de puntos.</summary>
    public static SignalSpec FromFile(string path)
    {
        var points = new SignalSpec(SignalShape.File, Table: System.IO.File.ReadAllText(path)).Points();
        if (points.Length > MaxFilePoints) throw new InvalidDataException($"{Path.GetFileName(path)} trae {points.Length} puntos; el generador de archivo admite hasta {MaxFilePoints}.");
        return new(SignalShape.File, Table: string.Join('\n', points.Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Time:R} {p.Value:R}"))));
    }

    /// <summary>Puntos que admite una tabla de archivo.</summary>
    public const int MaxFilePoints = 20_000;

    /// <summary>Los puntos de <see cref="Table"/> ordenados como vienen; vacío si no hay tabla.</summary>
    public (double Time, double Value)[] Points()
    {
        var points = new List<(double, double)>();
        Span<Range> cols = stackalloc Range[3];
        foreach (var line in (Table ?? "").AsSpan().EnumerateLines())
        {
            // La coma solo separa columnas si no hay otro separador; si lo hay, es la decimal (un CSV de Excel en español).
            if (line.SplitAny(cols, " \t;", StringSplitOptions.RemoveEmptyEntries) < 2 && line.SplitAny(cols, ",", StringSplitOptions.RemoveEmptyEntries) < 2) continue;
            // Pegada al final de una columna («0.0035, 5.5») la coma también separa.
            if (Number(line[cols[0]].TrimEnd(','), out double t) && Number(line[cols[1]].TrimEnd(','), out double v)) points.Add((t, v));
        }
        return [.. points];
    }

    private static bool Number(ReadOnlySpan<char> text, out double value)
    {
        Span<char> dotted = stackalloc char[40];
        value = 0;
        if (text.Length > dotted.Length) return false;
        text.Replace(dotted, ',', '.');
        return double.TryParse(dotted[..text.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>El nivel más alto que alcanza (V): la tensión de la fuente para los avisos, que no pueden mirar el Value que la simulación ignora.</summary>
    public double PeakVolts() =>
        Shape == SignalShape.File ? Points().Select(p => p.Value).DefaultIfEmpty(0).Max()
        : Shape == SignalShape.Dc || Frequency <= 0 ? Offset
        : Shape == SignalShape.Pulse ? Math.Max(Offset, Offset + Amplitude)
        : Offset + Math.Abs(Amplitude);

    /// <summary>Texto corto para la etiqueta del esquema y la lista de materiales: «seno ±2 V 50 Hz», «pulso 3,3 V 1 kHz», «archivo».</summary>
    public string Label()
    {
        static string Volts(double v) => Editor.UnitValue.Format(Math.Abs(v), "V") is { Length: > 0 } text ? (v < 0 ? "-" : "") + text : "0 V";
        if (Shape == SignalShape.File) return "archivo";
        if (Shape == SignalShape.Dc || Frequency <= 0) return Volts(Offset);
        string hz = Editor.UnitValue.Format(Frequency, "Hz");
        return Shape switch
        {
            SignalShape.Sine => $"seno ±{Volts(Amplitude)} {hz}",
            SignalShape.Square => $"cuadrada ±{Volts(Amplitude)} {hz}",
            SignalShape.Triangle => $"triangular ±{Volts(Amplitude)} {hz}",
            _ => $"pulso {Volts(Amplitude)} {hz}",
        };
    }

    /// <summary>La forma de onda que sella el simulador. Una frecuencia ≤ 0 deja la señal en su Offset.</summary>
    public Waveform ToWaveform()
    {
        if (Shape == SignalShape.File) return new Piecewise(Delay == 0 ? Points() : [.. Points().Select(p => (p.Time + Delay, p.Value))]);
        if (Shape == SignalShape.Dc || Frequency <= 0) return new Dc(Offset);
        double period = 1 / Frequency, duty = Math.Clamp(Duty, 0, 1);
        return Shape switch
        {
            SignalShape.Sine => new Sine(Amplitude, Frequency, Offset, delay: Delay),
            SignalShape.Square => new Pulse(Offset - Amplitude, Offset + Amplitude, period, duty * period, Delay),
            // Sube medio periodo y baja el otro medio, empezando en el valle.
            SignalShape.Triangle => new Pulse(Offset - Amplitude, Offset + Amplitude, period, 0, Delay, period / 2, period / 2),
            _ => new Pulse(Offset, Offset + Amplitude, period, duty * period, Delay),
        };
    }
}
