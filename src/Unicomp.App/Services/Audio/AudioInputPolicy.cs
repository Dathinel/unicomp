// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

namespace Unicomp.App.Services.Audio;

/// <summary>
/// Cuándo puede el micrófono real del PC ser la fuente de un micrófono simulado. La captura va en tiempo de pared y el micrófono simulado en
/// tiempo virtual: solo coinciden a ×1. Con el micro emulado (×0,15–0,25) o con la velocidad ajustada por debajo de 1 la cola de captura se
/// descartaría o se rellenaría con silencio, y el sonido llegaría cortado: no se ofrece (usa un WAV o un generador, que siguen al tiempo virtual).
/// </summary>
public static class AudioInputPolicy
{
    /// <summary>null si se puede; si no, el motivo en una frase.</summary>
    public static string? RealMicrophoneBlockedBecause(double speedSetting, bool microEmulated)
    {
        if (microEmulated) return "con un micro emulado la simulación va más lenta que el tiempo real y el micrófono del PC llegaría cortado";
        if (Math.Abs(speedSetting - 1) > 1e-9) return $"la simulación está a ×{speedSetting:0.##} y el micrófono del PC solo va a ×1";
        return null;
    }
}
