// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Buffers.Binary;

namespace Unicomp.Core.Audio;

/// <summary>Forma de la señal de un <see cref="SignalSource"/>.</summary>
public enum AudioWave { Sine, Square, Sweep, WhiteNoise, PinkNoise }

/// <summary>
/// Generador de señales para un micrófono (§6.4): senoidal, cuadrada, barrido logarítmico, ruido blanco y rosa, con el nivel en
/// dB SPL (eficaz; 94 dB = 1 Pa). Determinista: el ruido sale de una semilla fija.
/// </summary>
public sealed class SignalSource(AudioWave shape, double hertz, double levelDbSpl, double sweepToHertz = 0, double sweepSeconds = 1, ulong seed = 1) : IAudioSource
{
    private readonly double _rms = AudioFormat.PascalsFromDb(levelDbSpl);
    private long _n;
    private double _phase;
    private ulong _state = seed == 0 ? 1 : seed;
    private double _b0, _b1, _b2, _b3, _b4, _b5, _b6;

    public void Rewind()
    {
        _n = 0;
        _phase = 0;
        _state = seed == 0 ? 1 : seed;
        (_b0, _b1, _b2, _b3, _b4, _b5, _b6) = (0, 0, 0, 0, 0, 0, 0);
    }

    public int Read(Span<float> destination)
    {
        for (int i = 0; i < destination.Length; i++)
        {
            destination[i] = (float)Next();
            _n++;
        }

        return destination.Length;
    }

    private double Next()
    {
        switch (shape)
        {
            case AudioWave.Sine:
                return _rms * Math.Sqrt(2) * Math.Sin(Advance(hertz));
            case AudioWave.Square:
                return _rms * (Advance(hertz) % (2 * Math.PI) < Math.PI ? 1 : -1);
            case AudioWave.Sweep:
            {
                double t = _n / (double)AudioFormat.SampleRate;
                double f = hertz * Math.Pow(Math.Max(sweepToHertz, 1) / Math.Max(hertz, 1), (t % sweepSeconds) / sweepSeconds);
                return _rms * Math.Sqrt(2) * Math.Sin(Advance(f));
            }
            case AudioWave.WhiteNoise:
                return _rms * Gauss();
            default:
            {
                // Filtro de Paul Kellet (−3 dB por octava); 0,11 deja la potencia cerca de la del ruido blanco.
                double white = Gauss();
                _b0 = 0.99886 * _b0 + white * 0.0555179;
                _b1 = 0.99332 * _b1 + white * 0.0750759;
                _b2 = 0.96900 * _b2 + white * 0.1538520;
                _b3 = 0.86650 * _b3 + white * 0.3104856;
                _b4 = 0.55000 * _b4 + white * 0.5329522;
                _b5 = -0.7616 * _b5 - white * 0.0168980;
                double pink = _b0 + _b1 + _b2 + _b3 + _b4 + _b5 + _b6 + white * 0.5362;
                _b6 = white * 0.115926;
                return _rms * pink * 0.11;
            }
        }
    }

    private double Advance(double frequency)
    {
        _phase += 2 * Math.PI * frequency / AudioFormat.SampleRate;
        if (_phase > 1e6) _phase %= 2 * Math.PI;
        return _phase;
    }

    private double Uniform()
    {
        _state ^= _state << 13;
        _state ^= _state >> 7;
        _state ^= _state << 17;
        return (_state >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>Normal estándar por Box–Muller.</summary>
    private double Gauss() => Math.Sqrt(-2 * Math.Log(1 - Uniform())) * Math.Cos(2 * Math.PI * Uniform());
}

/// <summary>Un aplauso sintético: silencio y, a los <c>startSeconds</c>, una ráfaga de ruido con envolvente exponencial (τ = 8 ms) y un par de rebotes más flojos.</summary>
public sealed class ClapSource(double startSeconds, double peakPascals = 6, ulong seed = 7) : IAudioSource
{
    private readonly SignalSource _noise = new(AudioWave.WhiteNoise, 0, AudioFormat.DbFromPascals(1), seed: seed);
    private long _n;

    public void Rewind()
    {
        _n = 0;
        _noise.Rewind();
    }

    public int Read(Span<float> destination)
    {
        _noise.Read(destination);
        for (int i = 0; i < destination.Length; i++)
        {
            double t = _n++ / (double)AudioFormat.SampleRate - startSeconds;
            double envelope = t < 0 ? 0 : Burst(t) + 0.45 * Burst(t - 0.012) + 0.2 * Burst(t - 0.027);
            destination[i] *= (float)(peakPascals * envelope);
        }

        return destination.Length;
    }

    private static double Burst(double t) => t < 0 ? 0 : Math.Exp(-t / 0.008);
}

/// <summary>Muestras ya hechas en pascales (las que inyecta una prueba o carga un archivo); al acabar, silencio o vuelta al principio.</summary>
public sealed class SampleSource(float[] pascals, bool loop = false) : IAudioSource
{
    private int _next;

    public void Rewind() => _next = 0;

    public int Read(Span<float> destination)
    {
        int given = 0;
        while (given < destination.Length && pascals.Length > 0)
        {
            if (_next >= pascals.Length)
            {
                if (!loop) break;
                _next = 0;
            }

            int count = Math.Min(destination.Length - given, pascals.Length - _next);
            pascals.AsSpan(_next, count).CopyTo(destination[given..]);
            _next += count;
            given += count;
        }

        return given;
    }
}

/// <summary>WAV sin compresión (PCM de 8, 16, 24 y 32 bits, o <c>float</c> de 32): leído a mono de <see cref="AudioFormat.SampleRate"/>, y escrito a PCM de 16 bits.</summary>
public static class WavFile
{
    /// <summary>Lee el archivo y devuelve sus muestras normalizadas (−1..1) a 48 kHz mono; quien lo usa como fuente las escala a pascales.</summary>
    public static float[] Read(ReadOnlySpan<byte> file)
    {
        if (file.Length < 44 || !file[..4].SequenceEqual("RIFF"u8) || !file.Slice(8, 4).SequenceEqual("WAVE"u8)) throw new InvalidDataException("No es un archivo WAV.");
        int format = 0, channels = 0, rate = 0, bits = 0;
        ReadOnlySpan<byte> data = default;
        for (int at = 12; at + 8 <= file.Length;)
        {
            var id = file.Slice(at, 4);
            int size = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file[(at + 4)..]), (uint)(file.Length - at - 8));
            var body = file.Slice(at + 8, size);
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                // WAVE_FORMAT_EXTENSIBLE: el formato de verdad va en los dos primeros bytes del GUID.
                if (format == 0xFFFE && size >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(body[24..]);
            }
            else if (id.SequenceEqual("data"u8))
            {
                data = body;
            }

            at += 8 + size + (size & 1);
        }

        if (channels < 1 || rate < 1 || data.IsEmpty) throw new InvalidDataException("El WAV no trae fmt o data.");
        bool pcm = format == 1 && bits is 8 or 16 or 24 or 32;
        if (!pcm && !(format == 3 && bits == 32)) throw new InvalidDataException($"WAV no soportado (formato {format}, {bits} bits): usa PCM o float de 32 bits.");
        int bytes = bits / 8, frames = data.Length / (bytes * channels);
        var mono = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            double sum = 0;
            for (int c = 0; c < channels; c++)
            {
                var s = data[((f * channels + c) * bytes)..];
                sum += format == 3 ? BitConverter.ToSingle(s) : bits switch
                {
                    8 => (s[0] - 128) / 128.0,
                    16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768.0,
                    24 => (s[0] | s[1] << 8 | (sbyte)s[2] << 16) / 8388608.0,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648.0,
                };
            }

            mono[f] = (float)(sum / channels);
        }

        if (rate == AudioFormat.SampleRate) return mono;
        int outCount = (int)((long)frames * AudioFormat.SampleRate / rate);
        var resampled = new float[outCount];
        for (int i = 0; i < outCount; i++)
        {
            double at = i * (double)rate / AudioFormat.SampleRate;
            int i0 = Math.Min((int)at, frames - 1), i1 = Math.Min(i0 + 1, frames - 1);
            resampled[i] = (float)(mono[i0] + (mono[i1] - mono[i0]) * (at - i0));
        }

        return resampled;
    }

    /// <summary>PCM de 16 bits mono; la amplitud sale recortada a −1..1.</summary>
    public static byte[] Write(ReadOnlySpan<float> samples, int sampleRate = AudioFormat.SampleRate)
    {
        var file = new byte[44 + samples.Length * 2];
        "RIFF"u8.CopyTo(file);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), 36 + samples.Length * 2);
        "WAVEfmt "u8.CopyTo(file.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(24), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(28), sampleRate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(34), 16);
        "data"u8.CopyTo(file.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(40), samples.Length * 2);
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(44 + i * 2), (short)Math.Round(Math.Clamp(samples[i], -1f, 1f) * 32767));
        return file;
    }
}
