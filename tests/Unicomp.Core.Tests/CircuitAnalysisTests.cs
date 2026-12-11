// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Del Circuit al simulador y a los avisos, con el catálogo de pruebas.</summary>
public class CircuitAnalysisTests
{
    private static Circuit.Circuit LedCircuit(bool withResistor)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("D1", "led_5mm_rojo"));
        if (withResistor)
        {
            c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
            c.Connect(new("V1", "+"), new("R1", "1"));
            c.Connect(new("R1", "2"), new("D1", "anodo"));
        }
        else c.Connect(new("V1", "+"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("V1", "-"));
        return c;
    }

    [Fact]
    public void Led_con_330_ohm_a_5_V_desde_el_circuit_da_unos_10_mA_y_ningun_aviso()
    {
        var catalog = TestCatalog.Create();
        var circuit = LedCircuit(withResistor: true);
        var s = CircuitAnalysis.Simulation(circuit, catalog);
        Assert.Equal(0, s.Nodes.Node(new("V1", "-")));
        Assert.Equal(s.Nodes.Node(new("R1", "2")), s.Nodes.Node(new("D1", "A")));
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.InRange(s.Elements["D1"].Current, 9e-3, 11e-3);
        Assert.Empty(CircuitAnalysis.Warnings(circuit, catalog));
    }

    [Fact]
    public void Led_sin_resistencia_y_corto_avisan()
    {
        var catalog = TestCatalog.Create();
        Assert.Contains(CircuitAnalysis.Warnings(LedCircuit(withResistor: false), catalog), w => w.Code == "LED_SIN_RESISTENCIA");
        var shorted = LedCircuit(withResistor: true);
        shorted.Connect(new("V1", "+"), new("V1", "-"));
        Assert.Contains(CircuitAnalysis.Warnings(shorted, catalog), w => w.Code == "CORTO" && w.ComponentId == "V1");
    }

    [Fact]
    public void Cinco_voltios_a_un_pin_de_3_3_V_del_esp32_avisa()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("U1", "esp32_devkit_30p"));
        c.Connect(new("V1", "+"), new("U1", "G2"));
        c.Connect(new("V1", "-"), new("U1", "GND"));
        var w = Assert.Single(CircuitAnalysis.Warnings(c, TestCatalog.Create()));
        Assert.Equal(("SOBRETENSION_PIN", "U1"), (w.Code, w.ComponentId));
        Assert.Contains("G2", w.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Montaje_con_pata_en_el_canal_y_dip_sin_cruzarlo_avisa_solo_con_el_layout()
    {
        var views = new CircuitViews(TestCatalog.Create());
        // Resistencia girada desde c10: la segunda pata cae en el canal. DIP en a10: sus dos filas quedan del mismo lado.
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10), rotation3D: 90);
        var u = views.AddComponent("dip8", anchor3D: new Hole("a", 20));
        Assert.Empty(CircuitAnalysis.Warnings(views.Circuit, views.Catalog));
        var warnings = CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout);
        var half = Assert.Single(warnings, w => w.Code == "PIN_A_MEDIAS");
        Assert.Equal(r, half.ComponentId);
        Assert.Contains("pin 2", half.Message, StringComparison.Ordinal);
        Assert.Equal(u, Assert.Single(warnings, w => w.Code == "DIP_CANAL").ComponentId);
        Assert.Equal(2, warnings.Count);
        // Bien montados (resistencia desde a10 a lo largo de la fila, DIP cruzando de e a f) no hay nada que avisar.
        // A 90° sus patas caerían en la misma tira (a10-e10) y sería PIEZA_PUENTEADA.
        views.Place3D(r, new Hole("a", 10));
        views.Place3D(u, new Hole("e", 20));
        Assert.Empty(CircuitAnalysis.Warnings(views.Circuit, views.Catalog, views.Layout));
    }

    [Fact]
    public void El_esp32_solo_da_3_3_V_si_su_vin_cuelga_de_una_fuente()
    {
        var catalog = TestCatalog.Create();
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("U1", "esp32_devkit_30p"));
        c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Connect(new("U1", "3V3"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("U1", "GND"));
        c.Connect(new("V1", "-"), new("U1", "GND"));
        var s = CircuitAnalysis.Simulation(c, catalog);
        s.Simulator.Step(1e-3);
        Assert.Equal(0, s.Elements["R1"].Current, 1e-9);
        c.Connect(new("V1", "+"), new("U1", "VIN"));
        s = CircuitAnalysis.Simulation(c, catalog);
        s.Simulator.Step(1e-3);
        Assert.InRange(s.Elements["R1"].Current, 9.9e-3, 10.1e-3);
    }
}
