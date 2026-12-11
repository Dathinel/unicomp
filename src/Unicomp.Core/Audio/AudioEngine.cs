// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Audio;

/// <summary>Algo de la simulación que suena (un zumbador): la frecuencia y el ciclo útil de la onda cuadrada con que lo excita el circuito.</summary>
public interface ISoundEmitter
{
    /// <summary>Frecuencia (Hz) de la onda; 0 si calla. Un activo da los 2300 Hz de su hoja; un pasivo, la del PWM que le llega.</summary>
    double SoundFrequency { get; }

    /// <summary>Ciclo útil de la cuadrada (0..1); las muestras salen sin continua, como las daría un piezo acoplado en alterna.</summary>
    double SoundDuty { get; }
}

/// <summary>
/// Sintetiza el sonido de la simulación (§6.4) en tiempo virtual, a <see cref="AudioFormat.SampleRate"/>, y lo entrega a un
/// <see cref="IAudioSink"/> en bloques de 10 ms. No remuestrea el MNA (a 10 kHz no representa un tono de 2,3 kHz con armónicos):
/// sintetiza la onda <b>del dispositivo</b>, con frecuencia y ciclo exactos, como cuadrada de banda limitada (PolyBLEP, sin plegado
/// de armónicos). Cada llamada a <see cref="Advance"/> usa el estado de los emisores de ese instante, así que un cambio de tono
/// llega con un retraso máximo de un paso del MNA (100 µs). Un solo hilo, el del mundo.
/// </summary>
public sealed class AudioEngine(IAudioSink sink, int blockSamples = AudioEngine.DefaultBlockSamples)
{
    public const int DefaultBlockSamples = AudioFormat.SampleRate / 100;

    private readonly float[] _block = new float[blockSamples];
    private readonly Dictionary<ISoundEmitter, double> _phases = new(ReferenceEqualityComparer.Instance);
    private double[] _volumes = [];
    private IReadOnlyList<ISoundEmitter>? _lastEmitters;
    private int _filled;
    private long _next;

    /// <summary>Ganancia general: 0,5 deja medio rango de margen al sumar varios zumbadores.</summary>
    public float MasterVolume { get; set; } = 0.5f;

    /// <summary>Volumen relativo (0..1) de cada emisor ahora (el activo, según su corriente); null: todos al máximo.</summary>
    public Func<ISoundEmitter, double>? VolumeOf { get; set; }

    /// <summary>Muestras sintetizadas desde el principio (o desde <see cref="Reset"/>).</summary>
    public long Samples => _next;

    /// <summary>La simulación se rearmó: el tiempo vuelve a 0 y las fases también.</summary>
    public void Reset()
    {
        _next = 0;
        _filled = 0;
        _phases.Clear();
        _lastEmitters = null;
    }

    /// <summary>Sintetiza hasta el instante <paramref name="time"/> (s del reloj del MNA) con el estado actual de <paramref name="emitters"/>.</summary>
    public void Advance(double time, IReadOnlyList<ISoundEmitter> emitters)
    {
        ArgumentNullException.ThrowIfNull(emitters);
        // El épsilon absorbe el redondeo de un reloj que suma 100 µs muchas veces (0,99999… s sería una muestra menos).
        long target = (long)Math.Floor(time * AudioFormat.SampleRate + 1e-6);
        if (target <= _next) return;
        int count = (int)Math.Min(target - _next, AudioFormat.SampleRate);
        if (_volumes.Length < emitters.Count) _volumes = new double[emitters.Count];
        var volumes = _volumes;
        for (int v = 0; v < emitters.Count; v++) volumes[v] = emitters[v].SoundFrequency > 0 ? Math.Clamp(VolumeOf?.Invoke(emitters[v]) ?? 1, 0, 1) : 0;
        for (int i = 0; i < count; i++)
        {
            double sum = 0;
            for (int v = 0; v < emitters.Count; v++)
            {
                if (volumes[v] <= 0) continue;
                sum += volumes[v] * Square(emitters[v]);
            }

            _block[_filled++] = (float)Math.Clamp(sum * MasterVolume, -1, 1);
            if (_filled == _block.Length) Flush();
        }

        _next += count;
        if (target - _next > 0) _next = target;
        // Los emisores que ya no están no guardan fase: cada vez que cambia la lista (un zumbador quitado y otro puesto no cambia la cuenta).
        if (!ReferenceEquals(emitters, _lastEmitters))
        {
            _lastEmitters = emitters;
            foreach (var stale in _phases.Keys.Where(k => !emitters.Contains(k)).ToList()) _phases.Remove(stale);
        }
    }

    /// <summary>Entrega lo sintetizado aunque no llene un bloque (al parar la simulación).</summary>
    public void Flush()
    {
        if (_filled == 0) return;
        sink.Write(_block.AsSpan(0, _filled));
        _filled = 0;
    }

    private double Square(ISoundEmitter emitter)
    {
        double frequency = emitter.SoundFrequency;
        double dt = Math.Min(frequency / AudioFormat.SampleRate, 0.5);
        double duty = Math.Clamp(emitter.SoundDuty, 0.01, 0.99);
        _phases.TryGetValue(emitter, out double t);
        double value = (t < duty ? 1.0 : -1.0) + Blep(t, dt) - Blep(t - duty < 0 ? t - duty + 1 : t - duty, dt) - (2 * duty - 1);
        t += dt;
        if (t >= 1) t -= 1;
        _phases[emitter] = t;
        return value;
    }

    /// <summary>Corrección de banda limitada de un escalón en t = 0 (PolyBLEP de 2 muestras).</summary>
    private static double Blep(double t, double dt)
    {
        if (t < dt)
        {
            double x = t / dt;
            return x + x - x * x - 1;
        }

        if (t > 1 - dt)
        {
            double x = (t - 1) / dt;
            return x * x + x + x + 1;
        }

        return 0;
    }
}

/// <summary>Guarda en memoria todo lo que le llega: la salida de las pruebas (sin altavoz) y la de «Grabar la salida a WAV».</summary>
public sealed class MemoryAudioSink : IAudioSink
{
    private readonly List<float> _samples = [];
    private readonly Lock _gate = new();

    public void Write(ReadOnlySpan<float> samples)
    {
        lock (_gate) _samples.AddRange(samples);
    }

    public int Count
    {
        get { lock (_gate) return _samples.Count; }
    }

    public float[] ToArray()
    {
        lock (_gate) return [.. _samples];
    }

    public void Clear()
    {
        lock (_gate) _samples.Clear();
    }
}
