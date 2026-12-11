// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class ElectricalModelRegressionTests
{
    private static PinDefinition Pin(string name, PinRole role = PinRole.Passive) =>
        new(name, PinKind.Leg, Vector3.Zero, new(0, -1, 0), Role: role);

    private static ComponentDefinition CatalogSwitch(string id, params string[] pins)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "build", "electrico.json"))) root = root.Parent;
        Assert.NotNull(root);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root.FullName, "build", "electrico.json")));
        var rule = json.RootElement.GetProperty(id);
        Assert.Equal("Switch", rule.GetProperty("model").GetString());
        string[][]? bonds = rule.TryGetProperty("bonds", out var groups)
            ? groups.EnumerateArray().Select(g => g.EnumerateArray().Select(p => p.GetString()!).ToArray()).ToArray() : null;
        var electrical = new ElectricalSpec(ElectricalModel.Switch)
        {
            Changeover = rule.TryGetProperty("changeover", out var contacts)
                ? new(contacts.GetProperty("common").GetString()!, contacts.GetProperty("first").GetString()!, contacts.GetProperty("second").GetString()!) : null,
        };
        return new(id, id, "basicos", "S", pins.Select(p => Pin(p)).ToArray(), electrical, new(SymbolKind.Switch)) { Bonds = bonds };
    }

    private static ComponentCatalog Catalog(params ComponentDefinition[] definitions) =>
        new(1, [.. TestCatalog.Create().Components, .. definitions]);

    private static ComponentCatalog ExportedCatalog() =>
        CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    private static void Run(Simulator sim)
    {
        for (int i = 0; i < 100; i++)
        {
            sim.Step(1e-4);
            Assert.True(sim.Converged);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Kcd11_solo_tiene_continuidad_cuando_esta_cerrado(bool closed)
    {
        var definition = CatalogSwitch("Interruptor_fusible_KCD11", "1", "2");
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc"));
        circuit.Components.Add(new("S1", definition.Id, Closed: closed));
        circuit.Components.Add(new("R1", "resistencia_330"));
        circuit.Connect(new("V1", "+"), new("S1", "1"));
        circuit.Connect(new("S1", "2"), new("R1", "1"));
        circuit.Connect(new("R1", "2"), new("V1", "-"));
        var simulation = CircuitAnalysis.Simulation(circuit, Catalog(definition));
        Assert.NotEqual(simulation.Nodes.Node(new("S1", "1")), simulation.Nodes.Node(new("S1", "2")));
        Run(simulation.Simulator);
        Assert.InRange(simulation.Elements["R1"].Current, closed ? 0.015 : 0, closed ? 0.0152 : 1e-7);
        double resistance = simulation.Simulator.MeasureResistance(simulation.Nodes.Node(new("S1", "1")), simulation.Nodes.Node(new("S1", "2")));
        Assert.True(closed ? resistance < 0.01 : resistance > 1e6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Spdt_conmuta_el_comun_sin_unir_las_tres_patas_y_sin_rearmar(bool closed)
    {
        var definition = CatalogSwitch("Interruptor_SPDT_SS12D00", "1", "2", "3");
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc"));
        circuit.Components.Add(new("S1", definition.Id, Closed: closed));
        circuit.Components.Add(new("R1", "resistencia_330"));
        circuit.Components.Add(new("R2", "resistencia_330"));
        circuit.Connect(new("V1", "+"), new("S1", "2"));
        circuit.Connect(new("S1", "1"), new("R1", "1"));
        circuit.Connect(new("S1", "3"), new("R2", "1"));
        circuit.Connect(new("R1", "2"), new("V1", "-"));
        circuit.Connect(new("R2", "2"), new("V1", "-"));
        using var live = new LiveSimulation(Catalog(definition));
        live.Set(circuit);
        foreach (bool state in new[] { closed, !closed, closed })
        {
            live.SetClosed("S1", state);
            var snapshot = live.Advance(0.001);
            Assert.True(snapshot.Converged);
            Assert.Equal(3, new[] { "1", "2", "3" }.Select(p => snapshot.Nodes.Node(new("S1", p))).Distinct().Count());
            Assert.InRange(snapshot.Current(state ? "R2" : "R1"), 0.015, 0.0152);
            Assert.InRange(Math.Abs(snapshot.Current(state ? "R1" : "R2")), 0, 1e-7);
        }
        Assert.Equal(1, live.Rebuilds);
    }

    [Theory]
    [InlineData("Buck_LM2596")]
    [InlineData("Buck_XL4015")]
    [InlineData("Buck_XL4016")]
    public void Buck_alimenta_carga_con_retorno_en_in_menos_sin_puente_externo(string id)
    {
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc", Value: 12));
        circuit.Components.Add(new("U1", id));
        circuit.Components.Add(new("R1", "resistencia_330", Value: 100));
        circuit.Connect(new("V1", "+"), new("U1", "IN+"));
        circuit.Connect(new("V1", "-"), new("U1", "IN-"));
        circuit.Connect(new("U1", "OUT+"), new("R1", "1"));
        circuit.Connect(new("R1", "2"), new("U1", "IN-"));
        var catalog = Catalog(ExportedCatalog().Get(id));
        var simulation = CircuitAnalysis.Simulation(circuit, catalog);
        Run(simulation.Simulator);
        Assert.InRange(simulation.Elements["R1"].Current, 0.049, 0.051);
        Assert.Equal(simulation.Nodes.Node(new("U1", "IN-")), simulation.Nodes.Node(new("U1", "OUT-")));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4.49)]
    [InlineData(4.5)]
    [InlineData(5)]
    public void L293d_exige_vcc1_valida_para_conducir_en_ambos_canales(double logicVolts)
    {
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc", Value: 12));
        circuit.Components.Add(new("V2", "fuente_dc"));
        circuit.Components.Add(new("V3", "fuente_dc", Value: Math.Max(logicVolts, 0)));
        circuit.Components.Add(new("U1", "L293D"));
        circuit.Connect(new("V1", "+"), new("U1", "8"));
        circuit.Connect(new("V1", "-"), new("U1", "4"));
        circuit.Connect(new("V2", "-"), new("U1", "4"));
        circuit.Connect(new("V3", "-"), new("U1", "4"));
        if (logicVolts >= 0) circuit.Connect(new("V3", "+"), new("U1", "16"));
        foreach (string pin in new[] { "1", "2", "9", "10" }) circuit.Connect(new("V2", "+"), new("U1", pin));
        foreach (string pin in new[] { "7", "15" }) circuit.Connect(new("V1", "-"), new("U1", pin));
        string[] outputs = ["3", "6", "11", "14"];
        for (int i = 0; i < outputs.Length; i++)
        {
            string reference = $"R{i + 1}";
            circuit.Components.Add(new(reference, "resistencia_330"));
            circuit.Connect(new("U1", outputs[i]), new(reference, "1"));
            circuit.Connect(new(reference, "2"), new("V2", i % 2 == 0 ? "-" : "+"));
        }
        var simulation = CircuitAnalysis.Simulation(circuit, Catalog(ExportedCatalog().Get("L293D")));
        Run(simulation.Simulator);
        for (int i = 0; i < outputs.Length; i++)
        {
            double amps = Math.Abs(simulation.Elements[$"R{i + 1}"].Current);
            Assert.InRange(amps, logicVolts >= 4.5 ? 0.01 : 0, logicVolts >= 4.5 ? 0.033 : 1e-7);
        }
        ((VoltageSource)simulation.Elements["V3"]).Waveform = new Dc(0);
        Run(simulation.Simulator);
        for (int i = 0; i < outputs.Length; i++) Assert.InRange(Math.Abs(simulation.Elements[$"R{i + 1}"].Current), 0, 1e-7);
    }

    [Fact]
    public void Rele_conmuta_com_nc_y_com_no_con_la_misma_bobina()
    {
        var relay = new ComponentDefinition("Rele_1CH", "Relé", "modulos", "K",
            [Pin("COM"), Pin("NC"), Pin("NO"), Pin("IN", PinRole.Input), Pin("GND", PinRole.Ground)],
            new(ElectricalModel.Relay), new(SymbolKind.Module));
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc"));
        circuit.Components.Add(new("V2", "fuente_dc", Value: 0));
        circuit.Components.Add(new("K1", relay.Id));
        circuit.Components.Add(new("R1", "resistencia_330"));
        circuit.Components.Add(new("R2", "resistencia_330"));
        circuit.Connect(new("V1", "+"), new("K1", "COM"));
        circuit.Connect(new("V1", "-"), new("K1", "GND"));
        circuit.Connect(new("V2", "-"), new("K1", "GND"));
        circuit.Connect(new("V2", "+"), new("K1", "IN"));
        circuit.Connect(new("K1", "NC"), new("R1", "1"));
        circuit.Connect(new("K1", "NO"), new("R2", "1"));
        circuit.Connect(new("R1", "2"), new("V1", "-"));
        circuit.Connect(new("R2", "2"), new("V1", "-"));
        var simulation = CircuitAnalysis.Simulation(circuit, Catalog(relay));
        foreach (bool energized in new[] { false, true, false })
        {
            ((VoltageSource)simulation.Elements["V2"]).Waveform = new Dc(energized ? 5 : 0);
            Run(simulation.Simulator);
            Assert.Equal(energized, Assert.IsType<Relay>(simulation.Elements["K1"]).Energized);
            Assert.InRange(simulation.Elements[energized ? "R2" : "R1"].Current, 0.015, 0.0152);
            Assert.InRange(Math.Abs(simulation.Elements[energized ? "R1" : "R2"].Current), 0, 1e-7);
        }
    }

    [Theory]
    [InlineData(12, (12 - 5.1) / 330)]
    [InlineData(-12, -(12 - 0.7) / 330)]
    [InlineData(4, 0)]
    public void Zener_publica_corriente_terminal_y_el_multimetro_cuenta_una_pieza(double volts, double expectedAmps)
    {
        var zener = new ComponentDefinition("zener", "Zener", "basicos", "D", [Pin("A", PinRole.Anode), Pin("K", PinRole.Cathode)],
            new(ElectricalModel.Diode, 5.1, MaxVoltage: 5.1, Zener: true), new(SymbolKind.Diode));
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc", Value: volts));
        circuit.Components.Add(new("D1", zener.Id));
        circuit.Components.Add(new("R1", "resistencia_330"));
        circuit.Connect(new("V1", "+"), new("R1", "1"));
        circuit.Connect(new("R1", "2"), new("D1", "K"));
        circuit.Connect(new("D1", "A"), new("V1", "-"));
        using var live = new LiveSimulation(Catalog(zener));
        live.Set(circuit);
        var snapshot = live.Advance(0.001);
        Assert.True(snapshot.Converged);
        Assert.InRange(snapshot.Current("D1"), expectedAmps - 0.0005, expectedAmps + 0.0005);
        Assert.Equal(snapshot.Current("R1"), snapshot.Current("D1"), 8);
        int cathode = snapshot.Nodes.Node(new("D1", "K")), anode = snapshot.Nodes.Node(new("D1", "A"));
        var reading = live.Measure(cathode, anode);
        Assert.False(reading.SeveralBranches);
        Assert.DoesNotContain("varias ramas", reading.Text, StringComparison.Ordinal);
        Assert.Equal(snapshot.Current("D1"), reading.Amps!.Value, 8);
        Assert.Equal(-reading.Amps.Value, live.Measure(anode, cathode).Amps!.Value, 8);
    }
}
