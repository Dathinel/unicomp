// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Tests;

/// <summary>
/// Modo caos, semilla 102 (paso 943): abrir un montaje de 1500 piezas dejaba la interfaz más de 100 s en la tabla de conexiones.
/// Cada PinsOf de un pin aún sin red lo daba de alta y tiraba el índice de pines por red, que el siguiente rehacía entero: cuadrático.
/// </summary>
public sealed class NetBuilderPinsOfTests
{
    [Fact]
    public void Preguntar_por_miles_de_pines_sueltos_es_lineal()
    {
        var nets = new NetBuilder(null);
        nets.Wire(Terminal.Of(new PinRef("R0", "1")), Terminal.Of(new PinRef("R0", "2")));
        var clock = Stopwatch.StartNew();
        for (int i = 1; i <= 8000; i++)
        {
            var pins = nets.PinsOf(Terminal.Of(new PinRef("R" + i, "1"))).ToList();
            Assert.Equal([new PinRef("R" + i, "1")], pins);
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"8000 consultas en {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(2, nets.PinsOf(Terminal.Of(new PinRef("R0", "1"))).Count());
        nets.Wire(Terminal.Of(new PinRef("R5", "1")), Terminal.Of(new PinRef("R0", "1")));
        Assert.Equal(3, nets.PinsOf(Terminal.Of(new PinRef("R0", "2"))).Count());
    }
}
