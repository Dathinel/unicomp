// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Audio;

/// <summary>Formato único del motor de audio: mono, 48 kHz, <c>float</c>. Lo que pida otro formato lo remuestrea quien lo abre.</summary>
public static class AudioFormat
{
    public const int SampleRate = 48_000;

    /// <summary>Presión sonora eficaz de 0 dB SPL (el umbral de audición, 20 µPa).</summary>
    public const double ReferencePascals = 20e-6;

    /// <summary>Presión eficaz (Pa) de un nivel en dB SPL: 94 dB = 1 Pa.</summary>
    public static double PascalsFromDb(double dbSpl) => ReferencePascals * Math.Pow(10, dbSpl / 20);

    public static double DbFromPascals(double pascals) => 20 * Math.Log10(Math.Max(pascals, 1e-12) / ReferencePascals);
}

/// <summary>
/// Por dónde sale el sonido de la simulación (§6.4): el motor entrega bloques mono de <see cref="AudioFormat.SampleRate"/> con la
/// amplitud normalizada (−1..1), en tiempo virtual. La App lo lleva a WASAPI; las pruebas, a memoria (<see cref="MemoryAudioSink"/>).
/// El motor de simulación no sabe nada de Windows: solo ve esta interfaz.
/// </summary>
public interface IAudioSink
{
    /// <summary>Un bloque de muestras consecutivas; el que lo llama no lo reutiliza hasta que vuelve.</summary>
    void Write(ReadOnlySpan<float> samples);
}

/// <summary>
/// De dónde viene el sonido que oye un micrófono simulado: muestras mono a <see cref="AudioFormat.SampleRate"/> en <b>pascales</b>
/// (presión sonora instantánea). Un generador, un archivo, el micrófono real del PC (WASAPI) o una señal inyectada por una prueba.
/// </summary>
public interface IAudioSource
{
    /// <summary>
    /// Llena <paramref name="destination"/> con las muestras siguientes y devuelve cuántas dio; si da menos de las pedidas, no hay más
    /// por ahora (un micrófono real que aún no capturó, un archivo que acabó) y el resto es silencio.
    /// </summary>
    int Read(Span<float> destination);

    /// <summary>Vuelve al principio: la simulación se rearmó y el tiempo vuelve a 0 (un aplauso de un solo uso ha de volver a sonar). Las fuentes en vivo (el micrófono del PC) no hacen nada.</summary>
    void Rewind() { }
}
