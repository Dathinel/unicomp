// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.Core.Timing;

namespace Unicomp.Core.Animation;

/// <summary>
/// El reloj de la barra de tiempo (ronda A1): dónde está el cabezal en ticks de Rodaje, si reproduce, si da la vuelta y cuántos
/// cuadros se enseñaron de los que tocaban («24 de 30 fps»). No sabe de ventanas: la interfaz le da el tiempo transcurrido de pared y
/// pinta lo que diga.
/// </summary>
public sealed class AnimationTransport
{
    private long _windowStart;
    private int _windowShown;
    private long _lastFrame = long.MinValue;
    private string? _report;

    public Rational Rate { get; private set; } = Rational.Fps30;
    public TimeRange Range { get; private set; } = new(0, 10 * Time.TicksPerSecond);

    /// <summary>Dónde está el cabezal, en ticks (entre cuadros mientras reproduce, para que la vista salga fluida).</summary>
    public long Ticks { get; private set; }

    public bool Playing { get; private set; }

    /// <summary>Al llegar al final vuelve al principio (Blender: la reproducción en bucle).</summary>
    public bool Loop { get; set; } = true;

    /// <summary>El cuadro en que está el cabezal (contado desde 0).</summary>
    public long Frame => new Time(Ticks).ToFrames(Rate);

    /// <summary>El tick exacto de ese cuadro: donde se evalúa al parar, al recorrer con las flechas y al renderizar.</summary>
    public long FrameStartTicks => Time.FromFrames(Frame, Rate).Ticks;

    /// <summary>El tick del primer cuadro que empieza en o después del inicio del rango.</summary>
    public long FirstFrameTicks
    {
        get
        {
            long frame = new Time(Range.Start).ToFrames(Rate);
            long ticks = Time.FromFrames(frame, Rate).Ticks;
            return ticks < Range.Start ? Time.FromFrames(frame + 1, Rate).Ticks : ticks;
        }
    }

    /// <summary>Cuadros que caben en el rango.</summary>
    public long LastFrame => new Time(Range.End - 1).ToFrames(Rate);

    /// <summary>Tras un tramo reproduciendo a menos de la tasa: «24 de 30 fps»; null si fue completo o no reproduce.</summary>
    public string? Report => _report;

    /// <summary>La animación cambió de tasa o de rango (al abrir, deshacer o editarlos): el cabezal se queda dentro.</summary>
    public void Configure(Rational rate, TimeRange range)
    {
        Rate = rate;
        Range = range;
        Ticks = Math.Clamp(Ticks, range.Start, Math.Max(range.Start, range.End - 1));
    }

    /// <summary>Lleva el cabezal a ese tick, dentro del rango; parado, cae en el cuadro que lo contiene.</summary>
    public void Seek(long ticks)
    {
        ticks = Math.Clamp(ticks, Range.Start, Math.Max(Range.Start, Range.End - 1));
        Ticks = Playing ? ticks : Time.FromFrames(new Time(ticks).ToFrames(Rate), Rate).Ticks;
        if (Ticks < Range.Start) Ticks = Range.Start;
    }

    public void SeekFrame(long frame) => Seek(Time.FromFrames(frame, Rate).Ticks);

    /// <summary>← y →: cuadro a cuadro, sin salir del rango.</summary>
    public void StepFrames(long frames)
    {
        Pause();
        SeekFrame(Math.Clamp(Frame + frames, new Time(Range.Start).ToFrames(Rate), LastFrame));
    }

    public void Play(long wallNow)
    {
        if (Playing) return;
        // Al final, reproducir vuelve a empezar (como Blender).
        if (Ticks >= Range.End - 1 || Frame >= LastFrame) Ticks = Range.Start;
        Playing = true;
        _windowStart = wallNow;
        _windowShown = 0;
        _lastFrame = long.MinValue;
        _report = null;
    }

    public void Pause()
    {
        if (!Playing) return;
        Playing = false;
        // Un rango que no empieza en borde de cuadro (importado): el cuadro que contiene el cabezal puede caer antes de su inicio.
        Ticks = Math.Max(Range.Start, FrameStartTicks);
    }

    /// <summary>
    /// Avanza el tiempo transcurrido de pared (ticks de Rodaje: <see cref="Time.TicksPerSecond"/> por segundo). Devuelve si el cabezal se
    /// movió. Cuenta los cuadros enseñados contra los que tocaban para <see cref="Report"/>, en tramos de un segundo.
    /// </summary>
    public bool Advance(long elapsed, long wallNow)
    {
        if (!Playing || elapsed <= 0) return false;
        long next = Ticks + elapsed;
        long length = Range.End - Range.Start;
        if (next >= Range.End)
        {
            if (Loop && length > 0) next = Range.Start + (next - Range.Start) % length;
            else
            {
                Ticks = Math.Max(Range.Start, Time.FromFrames(LastFrame, Rate).Ticks);
                Playing = false;
                return true;
            }
        }
        Ticks = next;
        long frame = Frame;
        if (frame != _lastFrame) _windowShown++;
        _lastFrame = frame;
        if (wallNow - _windowStart >= Time.TicksPerSecond)
        {
            long expected = (long)Math.Round((double)(wallNow - _windowStart) * Rate.Num / Rate.Den / Time.TicksPerSecond);
            _report = _windowShown < expected * 0.95 ? $"{_windowShown} de {expected} fps" : null;
            _windowStart = wallNow;
            _windowShown = 0;
        }
        return true;
    }

    /// <summary>Convierte un tiempo de Stopwatch en ticks de Rodaje.</summary>
    public static long FromStopwatch(long timestamp) => (long)(timestamp * ((double)Time.TicksPerSecond / System.Diagnostics.Stopwatch.Frequency));
}
