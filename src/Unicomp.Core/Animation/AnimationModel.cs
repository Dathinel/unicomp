// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Model;
using Rodaje.Core.Timing;

namespace Unicomp.Core.Animation;

/// <summary>
/// Cómo se va de una clave a la siguiente (manda la de la izquierda), como en Blender: <see cref="Constant"/>,
/// <see cref="Linear"/> y <see cref="Bezier"/> con manejadores; más las facilidades de Rodaje (<c>KeyframeMath</c>), con la
/// misma curva en las dos apps: <see cref="Ease"/> es la Bézier de tiempo de <see cref="AnimKey.Easing"/> (sin ella, suave).
/// </summary>
public enum KeyInterpolation
{
    Constant,
    Linear,
    Bezier,
    EaseIn,
    EaseOut,
    EaseInOut,
    Ease,
    Bounce,
    Elastic,
}

/// <summary>Los cinco manejadores de Blender; <see cref="AutoClamped"/> (sin pasarse) es el de fábrica.</summary>
public enum HandleType
{
    AutoClamped,
    Auto,
    Vector,
    Aligned,
    Free,
}

/// <summary>Qué hace la curva antes de la primera clave y después de la última. <see cref="Cycle"/> repite el tramo, como el modificador Ciclos de Blender en Repetir.</summary>
public enum Extrapolation
{
    Constant,
    Linear,
    Cycle,
}

public enum GeneratedKind
{
    Assembly,
    Explode,
    Turntable,
    SimulationTake,
}

/// <summary>Punto de un manejador: tiempo en ticks de Rodaje (puede caer entre ticks) y valor.</summary>
public readonly record struct Handle(double Time, double Value);

/// <summary>
/// Una clave de una F-curve: tiempo en ticks (705 600 000 por segundo) y valor. Los manejadores se guardan como en Blender;
/// los automáticos, vectoriales y alineados los recalcula <see cref="FCurveEvaluator.RecalculateHandles"/>, así que los
/// que trae el archivo para esos tipos solo cuentan como punto de partida.
/// </summary>
public sealed record AnimKey(long Time, double Value, KeyInterpolation Interp = KeyInterpolation.Bezier)
{
    public BezierEase? Easing { get; init; }
    public HandleType HandleTypeL { get; init; } = HandleType.AutoClamped;
    public HandleType HandleTypeR { get; init; } = HandleType.AutoClamped;
    public Handle HandleL { get; init; }
    public Handle HandleR { get; init; }
}

/// <summary>Las propiedades animables con nombre fijo (las demás son libres, como <c>explode.3</c> o el color de un material).</summary>
public static class AnimProperties
{
    /// <summary>Posición en mm, índices 0–2 (x, y, z).</summary>
    public const string Location = "location";
    /// <summary>Cuaternión w, x, y, z (índices 0–3): se interpola con slerp.</summary>
    public const string Rotation = "rotation";
    /// <summary>Euler XYZ en grados, índices 0–2, para quien quiera editar ejes en el editor de curvas.</summary>
    public const string RotationEuler = "rotationEuler";
    /// <summary>0 o 1, siempre constante.</summary>
    public const string Visible = "visible";
    public const string Opacity = "opacity";
    /// <summary>De un cable: cuánto de su recorrido se ve (0 nada, 1 entero), para que crezca en el montaje paso a paso (A2).</summary>
    public const string Grow = "grow";
}

/// <summary>Una F-curve: un canal (propiedad e índice) con sus claves ordenadas por tiempo.</summary>
public sealed class AnimChannel
{
    public string Property { get; set; } = "";
    public int Index { get; set; }
    public Extrapolation Extrapolation { get; set; }
    public List<AnimKey> Keys { get; set; } = [];
}

/// <summary>Una acción por objeto animado. Target: el Uid de un componente, el id de una pieza de Mechanics, de una cámara o de un cable, o <c>escena</c>.</summary>
public sealed class AnimAction
{
    public string Id { get; set; } = "";
    public string Target { get; set; } = "";
    public List<AnimChannel> Channels { get; set; } = [];
}

/// <summary>Objetivo de una cámara: distancia focal y sensor en mm, número f y distancia de enfoque en mm (0: sin profundidad de campo).</summary>
public sealed record CameraLens(double FocalLength = 50, double Sensor = 36, double FStop = 8, double FocusDistance = 0);

public sealed class AnimCamera
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public CameraLens Lens { get; set; } = new();
    /// <summary>Uid u objeto al que mira, o null si la orientan sus claves.</summary>
    public string? Target { get; set; }
}

/// <summary>Marcador con nombre en la línea de tiempo; con <see cref="CameraId"/>, desde él se ve por esa cámara.</summary>
public sealed record AnimMarker(long Time, string Name, string? CameraId = null);

/// <summary>Una animación generada (montaje paso a paso, explosionado, giro, toma de la simulación): Baked dice si ya son claves editables.</summary>
public sealed class GeneratedAnimation
{
    public string Id { get; set; } = "";
    public GeneratedKind Kind { get; set; }
    public Dictionary<string, string> Params { get; set; } = [];
    public bool Baked { get; set; }
}

/// <summary>Tramo de la animación en ticks, con <c>End</c> exclusivo.</summary>
public sealed record TimeRange(long Start, long End);

/// <summary>
/// La sección <c>animation</c> de montaje.json v5 (diseno-equipo-animacion-plataformas.md §2). Lee el montaje y nunca lo
/// escribe (D-001): mover R1 en la línea de tiempo no lo mueve en el montaje.
/// </summary>
public sealed class AnimationModel
{
    [System.Text.Json.Serialization.JsonConverter(typeof(RationalJsonConverter))]
    public Rational FrameRate { get; set; } = Rational.Fps30;
    public TimeRange Range { get; set; } = new(0, 10 * Time.TicksPerSecond);
    public List<AnimCamera> Cameras { get; set; } = [];
    public List<AnimMarker> Markers { get; set; } = [];
    public List<AnimAction> Actions { get; set; } = [];
    public List<GeneratedAnimation> Generated { get; set; } = [];

    /// <summary>Una sección que no dice nada: sin acciones, cámaras, marcadores ni generadas, con la tasa y el rango de fábrica.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Actions.Count == 0 && Cameras.Count == 0 && Markers.Count == 0 && Generated.Count == 0
        && FrameRate.Equals(Rational.Fps30) && Range == new TimeRange(0, 10 * Time.TicksPerSecond);

    /// <summary>Tick en que empieza el cuadro <paramref name="frame"/> (contado desde 0): exactamente el de Rodaje.</summary>
    public long FrameTicks(long frame) => Time.FromFrames(frame, FrameRate).Ticks;

    /// <summary>El cuadro que se ve en ese tick.</summary>
    public long FrameAt(long ticks) => new Time(ticks).ToFrames(FrameRate);

    /// <summary>Cuántos cuadros caen en el rango (el primero en o después de Start, antes de End).</summary>
    public long FrameCount() => Math.Max(0, FrameAt(Range.End - 1) - FirstFrame() + 1);

    /// <summary>El primer cuadro que empieza en o después de Start.</summary>
    public long FirstFrame()
    {
        long f = FrameAt(Range.Start);
        return FrameTicks(f) < Range.Start ? f + 1 : f;
    }

    /// <summary>El mayor índice de canal (una matriz 4×4 cabe de sobra).</summary>
    public const int MaxChannelIndex = 15;

    /// <summary>Lo que hace inválida la sección (nulos, rango vacío, claves desordenadas o no finitas), o null.</summary>
    public string? Problem()
    {
        if (Range is null || Cameras is null || Markers is null || Actions is null || Generated is null) return "«animation» trae una lista o el rango en null.";
        if (Range.End <= Range.Start) return "el rango de «animation» está vacío.";
        if (Cameras.Contains(null!) || Markers.Contains(null!) || Actions.Contains(null!) || Generated.Contains(null!)) return "«animation» trae un elemento null.";
        foreach (var action in Actions)
        {
            if (action.Channels is null || action.Channels.Contains(null!)) return $"la acción «{action.Id}» trae canales en null.";
            foreach (var channel in action.Channels)
            {
                if (channel.Keys is null || channel.Keys.Contains(null!)) return $"«{action.Id}.{channel.Property}[{channel.Index}]» trae claves en null.";
                // El evaluador reserva un hueco por índice: uno enorme en un archivo ajeno no puede pedir gigas de memoria.
                if (channel.Index is < 0 or > MaxChannelIndex) return $"«{action.Id}.{channel.Property}» tiene el índice {channel.Index}, fuera de 0–{MaxChannelIndex}.";
                for (int i = 0; i < channel.Keys.Count; i++)
                {
                    var k = channel.Keys[i];
                    if (!double.IsFinite(k.Value) || !double.IsFinite(k.HandleL.Time) || !double.IsFinite(k.HandleL.Value) || !double.IsFinite(k.HandleR.Time) || !double.IsFinite(k.HandleR.Value))
                        return $"«{action.Id}.{channel.Property}[{channel.Index}]» tiene una clave que no es un número.";
                    if (i > 0 && k.Time <= channel.Keys[i - 1].Time) return $"«{action.Id}.{channel.Property}[{channel.Index}]» tiene claves desordenadas o repetidas.";
                }
            }
        }
        return null;
    }
}

/// <summary>La tasa como <c>{"num": 30000, "den": 1001}</c>: Rational es un struct sin constructor que el generador pueda usar, y una tasa nula o negativa es un archivo dañado.</summary>
public sealed class RationalJsonConverter : System.Text.Json.Serialization.JsonConverter<Rational>
{
    public override Rational Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
    {
        if (reader.TokenType != System.Text.Json.JsonTokenType.StartObject) throw new System.Text.Json.JsonException("La tasa de cuadros debe ser {num, den}.");
        long num = 0, den = 0;
        while (reader.Read() && reader.TokenType != System.Text.Json.JsonTokenType.EndObject)
        {
            string? name = reader.GetString();
            reader.Read();
            if (name == "num") num = reader.GetInt64();
            else if (name == "den") den = reader.GetInt64();
            else reader.Skip();
        }
        if (num <= 0 || den <= 0) throw new System.Text.Json.JsonException($"Tasa de cuadros no válida: {num}/{den}.");
        return new Rational(num, den);
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, Rational value, System.Text.Json.JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteNumber("num", value.Num);
        writer.WriteNumber("den", value.Den);
        writer.WriteEndObject();
    }
}