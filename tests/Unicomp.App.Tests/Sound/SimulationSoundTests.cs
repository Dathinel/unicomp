// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Services.Sound;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Tests.Sound;

/// <summary>C3: qué suena (zumbadores con corriente) y que el beeper recibe el zumbido y los chasquidos.</summary>
public sealed class SimulationSoundTests
{
    private static ComponentCatalog Catalog()
    {
        var down = new Vector3(0, -1, 0);
        var up = new Vector3(0, 1, 0);
        var source = new ComponentDefinition("fuente_dc", "Fuente DC", "fuentes", "V",
            [new("+", PinKind.Terminal, new(0, 0.01f, 0.005f), up, Role: PinRole.PowerOut, NominalVoltage: 12), new("-", PinKind.Terminal, new(0, 0.01f, -0.005f), up, Role: PinRole.Ground)],
            new(ElectricalModel.Supply, 12), new(SymbolKind.Source));
        var buzzer = new ComponentDefinition("zumbador", "Zumbador 5 V", "basicos", "BZ",
            [new("+", PinKind.Leg, new(0, 0, 0), down), new("-", PinKind.Leg, new(0.00762f, 0, 0), down)],
            new(ElectricalModel.Module, 0, 5, 0.03), new(SymbolKind.Module));
        return new ComponentCatalog(1, [source, buzzer]);
    }

    private static Circuit BuzzerCircuit()
    {
        var c = new Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("BZ1", "zumbador"));
        c.Connect(new("V1", "+"), new("BZ1", "+"));
        c.Connect(new("BZ1", "-"), new("V1", "-"));
        return c;
    }

    [Fact]
    public void El_zumbador_con_corriente_suena_y_sin_instantanea_no()
    {
        var catalog = Catalog();
        var circuit = BuzzerCircuit();
        Assert.Empty(SimulationSoundModel.Buzzing(null, circuit, catalog));
        using var live = new LiveSimulation(catalog);
        live.Set(circuit);
        var snapshot = live.Advance(0.005);
        Assert.True(snapshot.Current("BZ1") > SimulationSoundModel.BuzzAmps);
        Assert.Equal(["BZ1"], SimulationSoundModel.Buzzing(snapshot, circuit, catalog));
    }

    [Fact]
    public void Buzz_y_pop_llegan_al_beeper_en_un_hilo_aparte()
    {
        var played = new List<(int Hertz, int Milliseconds)>();
        using var sounds = new SimulationSounds((hertz, milliseconds) => { lock (played) played.Add((hertz, milliseconds)); });

        sounds.Buzz(true);
        Assert.True(sounds.Buzzing);
        Assert.True(SpinWait.SpinUntil(() => { lock (played) return played.Count > 0; }, TimeSpan.FromSeconds(5)), "el zumbido no llegó al beeper");
        lock (played) Assert.Contains(played, p => p.Hertz == SimulationSounds.BuzzHertz && p.Milliseconds == 80);

        sounds.Buzz(false);
        sounds.Pop();
        Assert.True(sounds.PendingPops >= 0);
        Assert.True(SpinWait.SpinUntil(() =>
        {
            lock (played) return SimulationSounds.PopTones.All(t => played.Contains((t.Hertz, t.Milliseconds)));
        }, TimeSpan.FromSeconds(5)), "el chasquido no llegó al beeper");
    }
}
