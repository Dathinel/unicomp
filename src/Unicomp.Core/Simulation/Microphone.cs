// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Audio;

namespace Unicomp.Core.Simulation;

/// <summary>Un elemento que oye: su <see cref="Source"/> (si no tiene, lo que diga su estímulo) es el sonido que le llega.</summary>
public interface IAudioInput
{
    IAudioSource? Source { get; set; }
}

/// <summary>
/// Lee de una <see cref="IAudioSource"/> en el tiempo del MNA: muestras de 48 kHz en retención de orden cero, promediadas sobre la
/// ventana de cada paso (≈ 100 µs: un filtro de caja que hace de antialias hacia los 10 kHz del MNA). Guarda la historia de las
/// últimas 16 384 muestras: llamar dos veces con la misma ventana (las iteraciones de Newton) da lo mismo.
/// </summary>
internal sealed class AudioCursor(IAudioSource source, double origin)
{
    private const int Capacity = 1 << 14;
    private readonly float[] _ring = new float[Capacity];
    private long _read;

    /// <summary>Presión media (Pa) en la ventana (<paramref name="t0"/>, <paramref name="t1"/>] del reloj del MNA.</summary>
    public double Mean(double t0, double t1)
    {
        if (t1 <= t0) return 0;
        double rate = AudioFormat.SampleRate;
        long first = (long)Math.Floor((t0 - origin) * rate), last = (long)Math.Floor((t1 - origin) * rate);
        if (last < 0) return 0;
        while (_read <= last) Fill();
        double sum = 0;
        for (long i = Math.Max(first, 0); i <= last; i++)
        {
            if (i < _read - Capacity) continue;
            double from = Math.Max(t0, origin + i / rate), to = Math.Min(t1, origin + (i + 1) / rate);
            if (to > from) sum += _ring[i & (Capacity - 1)] * (to - from);
        }

        return sum / (t1 - t0);
    }

    private void Fill()
    {
        Span<float> chunk = stackalloc float[256];
        int given = Math.Clamp(source.Read(chunk), 0, chunk.Length);
        chunk[given..].Clear();
        foreach (float v in chunk) _ring[_read++ & (Capacity - 1)] = float.IsFinite(v) ? v : 0;
    }
}

/// <summary>
/// Micrófono analógico de electret con su amplificador (MAX4466, KY-037): el sonido que le llega pasa por la sensibilidad de la
/// cápsula (<c>sens</c>, V/Pa; −44 dBV/Pa ≈ 6,3 mV/Pa) y la ganancia del módulo y sale como tensión alterna montada sobre la
/// polarización VCC/2, detrás de la resistencia de salida; recortada a un margen de cada riel. Sin alimentación no da nada. El
/// sonido es el de su <see cref="Source"/> o, si no tiene, un tono de 1 kHz con el nivel (dB SPL) del estímulo (0 = silencio).
/// No modela el AGC del MAX9814 ni la banda de la cápsula (50 Hz–16 kHz: el MNA, a 10 kHz, ve hasta 5 kHz). Nodos: salida, masa, VCC.
/// </summary>
public sealed class Microphone : Element, IStimulated, IAudioInput
{
    private readonly Driver _out;
    private readonly double[] _amps = new double[3];
    private readonly double _sensitivity, _gain, _ohms, _bias, _margin;
    private AudioCursor? _cursor;
    private IAudioSource? _source, _tone;
    private double _stimulus;

    public Microphone(int @out, int gnd, int vcc, double sensitivity = 0.0063, double gain = 25, double ohms = 100, double bias = 0.5, double margin = 0.1)
        : base(@out, gnd, vcc)
    {
        _out = new Driver(@out, gnd);
        (_sensitivity, _gain, _ohms, _bias, _margin) = (sensitivity, gain, ohms, bias, margin);
    }

    /// <summary>El sonido que oye; null: el tono del estímulo.</summary>
    public IAudioSource? Source
    {
        get => _source;
        set
        {
            _source = value;
            _cursor = null;
        }
    }

    /// <summary>Nivel (dB SPL eficaces) de un tono de 1 kHz delante del micrófono; 0 o menos, silencio.</summary>
    public double Stimulus
    {
        get => _stimulus;
        set
        {
            _stimulus = value;
            _tone = null;
            if (_source is null) _cursor = null;
        }
    }

    /// <summary>Tensión alterna (V) de la última ventana, antes del recorte: lo que se ve en el osciloscopio sobre VCC/2.</summary>
    public double Signal { get; private set; }

    // La fem cambia con el tiempo y con el riel: el sello de la matriz no se puede reutilizar entre pasos.
    internal override bool IsNonlinear => true;

    internal override void StampMatrix(Stamper s)
    {
        double rail = s.V(Nodes[2]) - s.V(Nodes[1]);
        if (rail < 1)
        {
            _out.StampOff(s);
            return;
        }

        double pascals = s.Mode == AnalysisMode.Transient ? Pressure(s) : 0;
        Signal = pascals * _sensitivity * _gain;
        double low = -(_bias * rail - _margin), high = (1 - _bias) * rail - _margin;
        _out.Stamp(s, 1 / _ohms, Math.Clamp(Signal, low, Math.Max(high, low)), Nodes[2], Nodes[1], _bias);
    }

    internal override void StampRhs(Stamper s) => _out.StampRhs(s);

    private double Pressure(Stamper s)
    {
        if (_cursor is null)
        {
            var source = _source ?? (_stimulus > 0 ? _tone ??= new SignalSource(AudioWave.Sine, 1000, _stimulus) : null);
            if (source is null) return 0;
            _cursor = new AudioCursor(source, s.Time - s.Dt);
        }

        return _cursor.Mean(s.Time - s.Dt, s.Time);
    }

    internal override void Accept(Stamper s)
    {
        Current = _out.Delivered(s);
        Power = (s.V(Nodes[0]) - s.V(Nodes[1])) * Current;
        Array.Clear(_amps);
        _out.Terminals(s, _amps, 0, 1, 2);
    }

    internal override double?[] TerminalCurrents() => Known(_amps);
}
