// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Sync;
using Unicomp.Core.Tests.Avr;
using Unicomp.Core.Tests.Rp2040;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>El LED de la placa (D13 del Uno, Nano y Mega, GP25 de la Pico, G2 del NodeMCU-32S) sigue a su pin para que el 3D lo encienda.</summary>
public sealed class LedDePlacaTests
{
    [Theory]
    [InlineData("Placa_Uno_R3", 13)]
    [InlineData("Placa_Nano", 13)]
    [InlineData("Placa_Mega_2560", 13)]
    [InlineData("NodeMCU_32S", 2)]
    [InlineData("Placa_Pico", 25)]
    [InlineData("Placa_Pico_W", 30)]
    public void El_LED_de_la_placa_sigue_a_su_pin(string id, int gpio)
    {
        var catalog = id.StartsWith("Placa_Pico", StringComparison.Ordinal) ? Rp2040CosimTests.Catalog.Value : AvrCosimTests.Catalog.Value;
        var board = catalog.Get(id);
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("M1", id));
        var sim = CircuitAnalysis.Simulation(c, catalog, new HashSet<string> { "M1" });
        var port = new CircuitMcuPort(sim, "M1", family: McuFamily.Of(board), boardLed: board.Electrical.Mcu!.BuiltinLed);
        Assert.False(port.BoardLedOn);
        port.ApplyPinState(0, PinState.Create(gpio, PinMode.GpioOutput, true));
        Assert.True(port.BoardLedOn);
        port.ApplyPinState(0, PinState.Create(gpio, PinMode.GpioOutput, false));
        Assert.False(port.BoardLedOn);
        // Otro pin no lo toca; en entrada a 1 (pull-up) no se enciende.
        port.ApplyPinState(0, PinState.Create(gpio == 2 ? 4 : 3, PinMode.GpioOutput, true));
        port.ApplyPinState(0, PinState.Create(gpio, PinMode.Input, true));
        Assert.False(port.BoardLedOn);
    }

    /// <summary>El Uno emulado que pone D13 a 1: la instantánea lleva la placa entre las de LED encendido.</summary>
    [Fact]
    public void La_instantanea_dice_que_placas_tienen_el_LED_encendido()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "Placa_Uno_R3"));
        // sbi DDRB,5; sbi PORTB,5; rjmp .-2
        var host = new AvrHost().With("U1", File.ReadAllText(AvrRevision3Tests.HexOf(0x9A25, 0x9A2D, 0xCFFF)));
        using var live = new LiveSimulation(AvrCosimTests.Catalog.Value) { Micros = host };
        live.Set(c);
        var snap = live.Advance(0.01);
        for (int i = 0; i < 20 && !snap.BoardLeds.Contains("U1"); i++) snap = live.Advance(0.01);
        Assert.Contains("U1", snap.BoardLeds);
    }
}
