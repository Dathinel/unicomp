// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.Core.Cosim;

/// <summary>El cuanto de una corrida y su barrera: duración en ns, espera activa o con evento, y el aviso si la holgura no se cumple.</summary>
public readonly record struct CosimQuantum(ulong Ns, bool Spin, string? Warning = null);

/// <summary>
/// El cuanto (§2.4.4): 1 ms normal; en modo fino, la escalera según la holgura H del lazo rápido y si queda un núcleo libre para
/// la espera activa. La barrera con evento cuesta 17–19 µs (F0), así que por debajo de 20 µs solo la espera activa mantiene el coste.
/// </summary>
public static class CosimQuanta
{
    public const ulong NormalNs = 1_000_000;

    /// <summary>Lo que dura el modo fino tras la última salida que lo pidió.</summary>
    public const ulong FineHoldNs = 2_000_000;

    public static CosimQuantum Normal { get; } = new(NormalNs, false);

    /// <summary>Hay un núcleo libre para la espera activa: <c>núcleos − (micros + mundo + render + 2 de Jolt) ≥ 1</c>.</summary>
    public static bool FreeCore(int processors, int micros) => processors - (micros + 1 + 1 + 2) >= 1;

    /// <param name="slackMicros">Holgura del dispositivo más exigente de la red (µs).</param>
    /// <param name="freeCore">Queda un núcleo para la espera activa (<see cref="FreeCore"/>).</param>
    /// <param name="device">Cómo se llama en el aviso («el DS18B20 de la red T»).</param>
    public static CosimQuantum Fine(double slackMicros, bool freeCore, string device = "el dispositivo")
    {
        if (!(slackMicros > 0)) throw new ArgumentOutOfRangeException(nameof(slackMicros), slackMicros, "La holgura es positiva.");
        if (slackMicros >= 50) return new(50_000, false);
        if (slackMicros >= 20) return new(20_000, false);
        // El cuanto sale solo de la holgura (es lo que ve el micro, y tiene que ser igual en todos los equipos); el núcleo libre
        // decide solo la barrera: sin él, la de evento, que cuesta 17–19 µs por cuanto y hace más lenta la ventana fina.
        ulong ns = slackMicros >= 10 ? 10_000u : slackMicros >= 5 ? 5_000u : 2_000u;
        if (freeCore) return new(ns, true);
        return new(ns, false, string.Create(Unicomp.Core.Mechanics.SpanishNumbers.Culture,
            $"{device} necesita reaccionar en {slackMicros:0.#} µs; este equipo no tiene un núcleo libre para la espera activa y la simulación va más lenta mientras dura la conversación"));
    }
}
