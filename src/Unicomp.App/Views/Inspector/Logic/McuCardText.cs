// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;

namespace Unicomp.App.Views.Inspector.Logic;

/// <summary>Los textos de la ficha «Micro emulado» del inspector (diseno-micros-fisica.md §2.4.5), sin WinUI.</summary>
public static class McuCardText
{
    public static string Describe(string reference, McuStatus? status, DebugHalt? halt)
    {
        var es = SpanishNumbers.Culture;
        if (status is null) return $"{reference} no se emula: sin programa cargado (o la simulación está parada) se queda inerte, en gris.";
        if (!status.Live) return $"{reference} no corre: {status.Fault ?? "se cerró"}. El circuito sigue con sus pines al aire.";
        if (status.Halted && halt is not null && halt.Reference == reference)
            return string.Create(es, $"{reference} parado por el depurador en t = {halt.Seconds:0.000000} s: el mundo está quieto en ese instante.");
        var lines = new List<string>
        {
            double.IsFinite(status.Speed) ? $"Velocidad propia: ×{CosimSpeedMeter.Format(status.Speed)} del tiempo real" : "Velocidad propia: midiendo…",
            double.IsFinite(status.Busy) ? string.Create(es, $"CPU del invitado ocupada: {status.Busy * 100:0} %{(status.Busy > 0.9 ? " (su firmware no duerme)" : "")}") : "CPU del invitado ocupada: midiendo…",
            status.InstructionsPerSecond > 0 ? string.Create(es, $"{status.InstructionsPerSecond / 1e6:0.0} millones de instrucciones por segundo") : "Instrucciones por segundo: midiendo…",
        };
        if (double.IsFinite(status.Speed) && status.Speed < 0.5)
            lines.Add(string.Create(es, $"Un cliente por el 3333 recibe una trama cada {1 / status.Speed:0.0} s de reloj si el firmware manda una por segundo simulado."));
        return string.Join("\n", lines);
    }
}
