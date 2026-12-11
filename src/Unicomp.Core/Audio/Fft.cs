// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;

namespace Unicomp.Core.Audio;

/// <summary>FFT de radio 2 y la medida de frecuencia con la que las pruebas comprueban lo que suena (o lo que oye el micrófono).</summary>
public static class Fft
{
    /// <summary>En el sitio; la longitud es potencia de 2.</summary>
    public static void Transform(Span<Complex> data)
    {
        int n = data.Length;
        if (n == 0 || (n & (n - 1)) != 0) throw new ArgumentException("La longitud de la FFT debe ser una potencia de 2.", nameof(data));
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }

        for (int len = 2; len <= n; len <<= 1)
        {
            double angle = -2 * Math.PI / len;
            var step = new Complex(Math.Cos(angle), Math.Sin(angle));
            for (int start = 0; start < n; start += len)
            {
                var w = Complex.One;
                for (int k = 0; k < len / 2; k++)
                {
                    var even = data[start + k];
                    var odd = data[start + k + len / 2] * w;
                    data[start + k] = even + odd;
                    data[start + k + len / 2] = even - odd;
                    w *= step;
                }
            }
        }
    }

    /// <summary>
    /// La frecuencia (Hz) del pico más alto del espectro de <paramref name="samples"/>: ventana de Hann, relleno de ceros hasta
    /// potencia de 2 (al menos 4×, para afinar el pico) e interpolación parabólica sobre el logaritmo de la magnitud (error de
    /// centésimas de hercio con una senoidal limpia). Ignora lo que queda por debajo de <paramref name="minHertz"/>.
    /// </summary>
    public static double PeakFrequency(ReadOnlySpan<float> samples, int sampleRate = AudioFormat.SampleRate, double minHertz = 20)
    {
        if (samples.Length < 16) throw new ArgumentException("Hacen falta al menos 16 muestras.", nameof(samples));
        int n = 1;
        while (n < samples.Length * 4) n <<= 1;
        var data = new Complex[n];
        for (int i = 0; i < samples.Length; i++)
        {
            double hann = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (samples.Length - 1));
            data[i] = samples[i] * hann;
        }

        Transform(data);
        int first = Math.Max(1, (int)Math.Ceiling(minHertz * n / sampleRate));
        int best = first;
        double peak = 0;
        for (int k = first; k < n / 2; k++)
        {
            double magnitude = data[k].Magnitude;
            if (magnitude > peak) (peak, best) = (magnitude, k);
        }

        if (peak <= 0 || best <= 1 || best >= n / 2 - 1) return (double)best * sampleRate / n;
        double a = Math.Log(data[best - 1].Magnitude + 1e-30), b = Math.Log(peak + 1e-30), c = Math.Log(data[best + 1].Magnitude + 1e-30);
        double offset = 0.5 * (a - c) / (a - 2 * b + c);
        return (best + offset) * sampleRate / n;
    }
}
