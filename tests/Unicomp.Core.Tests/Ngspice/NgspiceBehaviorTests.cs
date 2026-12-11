// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests.Ngspice;

/// <summary>
/// Los behaviors con equivalente ngspice directo (docs/validacion-ngspice.md): el LDO, el buck y el op-amp se escriben
/// en el deck como fuentes B con la MISMA función limitada del motor, de modo que el .op de los dos tiene el mismo
/// punto fijo. El resto de behaviors (lógica, 555, optoacoplador, puente H) no tiene primitiva ngspice comparable y
/// queda cubierto por la teoría a mano de BehaviorsTests. Sin UNICOMP_NGSPICE se omiten.
/// </summary>
public class NgspiceBehaviorTests
{
    private static void Compare(NgspiceBench.Circuit c, int steps = 4)
    {
        for (int i = 0; i < steps; i++) c.Sim.Step(1e-3);
        Assert.True(c.Sim.Converged, $"Unicomp no converge en un circuito en el que ngspice sí (it={c.Sim.LastIterations})");
        NgspiceBench.CompareOp(c);
    }

    [NgspiceTheory]
    [InlineData(12, 1000)] // regulando: 5 V sobre 1 kΩ
    [InlineData(6, 1000)]  // dropout: 4 V sobre 1 kΩ
    [InlineData(1.5, 1000)] // apagado
    [InlineData(12, 2)]    // recorte: 1 A sobre 2 Ω → 2 V
    public void Ldo_7805_contra_su_fuente_limitada_equivalente(double vin, double load)
    {
        var c = new NgspiceBench.Circuit(3);
        c.AddDc(1, 0, vin);
        c.AddLdo(1, 0, 2);
        c.AddResistor(2, 0, load);
        Compare(c);
    }

    [NgspiceTheory]
    [InlineData(12, 10)] // regulando: ~5 V; la entrada absorbe P/(0,9·Vin)
    [InlineData(5, 10)]  // dropout: 5−1,2 = 3,8 V
    [InlineData(12, 1)]  // recorte de 3 A: 3 V sobre 1 Ω
    public void Buck_lm2596_contra_su_fuente_limitada_equivalente(double vin, double load)
    {
        var buck = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json")).Get("Buck_LM2596");
        var catalog = new ComponentCatalog(1, [.. TestCatalog.Create().Components, buck]);
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc", Value: vin));
        circuit.Components.Add(new("B1", buck.Id));
        circuit.Components.Add(new("R1", "resistencia_330", Value: load));
        circuit.Connect(new("V1", "+"), new("B1", "IN+"));
        circuit.Connect(new("V1", "-"), new("B1", "IN-"));
        circuit.Connect(new("B1", "OUT+"), new("R1", "1"));
        circuit.Connect(new("R1", "2"), new("B1", "IN-"));
        var nodes = CircuitAnalysis.Nodes(circuit, catalog);
        int input = nodes.Node(new("B1", "IN+")), inputLow = nodes.Node(new("B1", "IN-"));
        int output = nodes.Node(new("B1", "OUT+")), outputLow = nodes.Node(new("B1", "OUT-"));
        Assert.Equal(inputLow, outputLow);
        var c = new NgspiceBench.Circuit(nodes.Count);
        c.AddDc(input, inputLow, vin);
        c.AddBuck(input, inputLow, output, outputLow, vset: 5, limitAmps: 3);
        c.AddResistor(output, inputLow, load);
        Compare(c, 6);
    }

    [NgspiceFact]
    public void Opamp_seguidor_de_tension()
    {
        // V+ = 2,5 V, V− = salida: el lazo deja vout = 2,5 V en los dos motores.
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(1, 0, 5);
        c.AddDc(2, 0, 2.5);
        c.AddOpAmp(2, 3, 3, 1, 0);
        // El nodo de ganancia del canal en reposo se asienta contra su suelo con τ ≈ 0,7 ms: 16 pasos de 1 ms lo dejan en su punto fijo.
        Compare(c, 16);
    }

    [NgspiceFact]
    public void Opamp_inversor_de_ganancia_menos_dos()
    {
        // V+ = 1,5 V de bias; entrada 2 V por 10 kΩ y realimentación de 20 kΩ: vout = 1,5 − 0,5·2 = 0,5 V.
        var c = new NgspiceBench.Circuit(6);
        c.AddDc(1, 0, 5);
        c.AddDc(2, 0, 1.5);
        c.AddDc(3, 0, 2);
        c.AddResistor(3, 4, 10e3);
        c.AddResistor(4, 5, 20e3);
        c.AddOpAmp(2, 4, 5, 1, 0);
        Compare(c, 16);
    }

    [NgspiceTheory]
    [InlineData(0)]      // suelo: la unión baja sujeta el nodo de ganancia contra la etapa de entrada (21 mV)
    [InlineData(0.0158)] // la oscuridad de la estación (31 mV)
    [InlineData(0.05)]
    [InlineData(2.5)]    // zona lineal: entrada + Vos
    [InlineData(5)]      // saturación alta (3,988 V con 30 kΩ)
    public void Opamp_con_los_parametros_del_LM358_seguidor_con_30k(double vin)
    {
        // Los parámetros del catálogo (electrico.json): Vos 2 mV, rodilla de 25,85 mV, suelo −21,1 mV y techo VCC − 1,0054 V.
        var c = new NgspiceBench.Circuit(4);
        c.AddDc(1, 0, 5);
        c.AddDc(2, 0, vin);
        c.AddOpAmp(2, 3, 3, 1, 0, dropHi: 1.0054, dropLo: -0.0211, vos: 0.002, knee: 0.02585, inputRange: 0.1003);
        c.AddResistor(3, 0, 30e3);
        Compare(c, 16);
    }

    [NgspiceTheory]
    [InlineData(3, 1, true)]  // V+ > V−: satura arriba, a ~3,5 V con Vcc = 5 (LM358 no es rail-to-rail)
    [InlineData(1, 3, false)] // V+ < V−: satura abajo, a ~0,01 V
    public void Opamp_comparador_satura_al_riel(double vPos, double vNeg, bool _)
    {
        var c = new NgspiceBench.Circuit(5);
        c.AddDc(1, 0, 5);
        c.AddDc(2, 0, vPos);
        c.AddDc(3, 0, vNeg);
        c.AddOpAmp(2, 3, 4, 1, 0);
        c.AddResistor(4, 0, 10e3);
        Compare(c, 16);
    }
}
