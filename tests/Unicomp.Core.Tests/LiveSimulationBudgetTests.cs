// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Editor;

namespace Unicomp.Core.Tests;

/// <summary>
/// Modo caos, semilla 101 (paso 753 y paso 365 con el exe con símbolos): con un paso del integrador diminuto (Preferencias, valor
/// absurdo) y «lo más rápido», un tramo de la marcha eran decenas de miles de pasos con el candado de la simulación tomado; el
/// osciloscopio de la interfaz esperaba ese candado y la ventana dejaba de atender más de 10 s. El tramo de la marcha tiene tope de
/// tiempo de pared; un Advance pedido a mano sigue llegando hasta donde se pidió.
/// </summary>
public sealed class LiveSimulationBudgetTests
{
    [Fact]
    public void Un_tramo_de_la_marcha_suelta_el_candado_a_tiempo_aunque_el_paso_sea_diminuto()
    {
        using var live = new LiveSimulation(EstacionMeteoTests.Catalog) { Step = 1e-6 };
        live.Set(EstacionMeteoTests.Estacion());
        live.Advance(1e-5);
        var clock = Stopwatch.StartNew();
        var snapshot = live.Advance(0.05, TimeSpan.FromMilliseconds(50));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1), $"el tramo tardó {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.True(snapshot.Time < 0.05, "con el tope no llega al final del tramo");
        Assert.Equal(snapshot.Time + 1e-4, live.Advance(1e-4).Time, 9);
    }
}
