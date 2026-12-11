// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;

namespace Unicomp.Core.Tests;

public class WarningRegresionTests
{
    private static PinDefinition Pin(string name, PinRole role) =>
        new(name, PinKind.Leg, Vector3.Zero, new(0, -1, 0), Role: role);

    private static ComponentCatalog Catalog()
    {
        var basic = TestCatalog.Create();
        var rgb = new ComponentDefinition("rgb", "LED RGB", "pruebas", "LED",
            [Pin("R", PinRole.Anode), Pin("G", PinRole.Anode), Pin("B", PinRole.Anode), Pin("C", PinRole.Cathode)],
            new(ElectricalModel.Module, MaxCurrent: 0.02, Behavior: "rgb-led"), new(SymbolKind.Module));
        var display = new ComponentDefinition("display", "Display", "pruebas", "U",
            [.. Enumerable.Range(1, 10).Select(n => Pin(n.ToString(System.Globalization.CultureInfo.InvariantCulture), n is 3 or 8 ? PinRole.Anode : PinRole.Cathode))],
            new(ElectricalModel.Module, MaxCurrent: 0.02, Behavior: "seven-segment"), new(SymbolKind.Module))
        { Bonds = [["3", "8"]] };
        return new(1, [.. basic.Components, rgb, display]);
    }

    private static CircuitViews RgbCircuit(string directChannel, bool inverted = false)
    {
        var views = new CircuitViews(Catalog());
        string supply = views.AddComponent("fuente_dc");
        string rgb = views.AddComponent("rgb");
        views.Connect(new(supply, inverted ? "+" : "-"), new(rgb, "C"));
        foreach (string channel in new[] { "R", "G", "B" })
        {
            var feed = new PinRef(supply, inverted ? "-" : "+");
            if (channel != directChannel)
            {
                string resistor = views.AddComponent("resistencia_330");
                views.Connect(feed, new(resistor, "1"));
                feed = new(resistor, "2");
            }
            views.Connect(feed, new(rgb, channel));
        }
        return views;
    }

    [Theory]
    [InlineData("R")]
    [InlineData("G")]
    [InlineData("B")]
    public void RGB_avisa_por_el_canal_directo_aunque_los_otros_tengan_resistencia(string channel)
    {
        var views = RgbCircuit(channel);
        var warning = Assert.Single(CircuitAnalysis.Warnings(views.Circuit, views.Catalog), w => w.Code == "LED_SIN_RESISTENCIA");
        Assert.Equal(channel, warning.PinId);
    }

    [Theory]
    [InlineData("R")]
    [InlineData("G")]
    [InlineData("B")]
    public void Arreglar_RGB_inserta_la_resistencia_en_el_canal_del_aviso(string channel)
    {
        var views = RgbCircuit(channel);
        var warning = Assert.Single(CircuitAnalysis.Warnings(views.Circuit, views.Catalog), w => w.Code == "LED_SIN_RESISTENCIA");
        Assert.Equal(channel, warning.PinId);
        var before = views.Circuit.Components.Select(c => c.Reference).ToHashSet();

        Assert.Null(WarningFixes.Apply(views, warning));

        var resistor = Assert.Single(views.Circuit.Components, c => !before.Contains(c.Reference));
        var nodes = CircuitAnalysis.Nodes(views.Circuit, views.Catalog);
        Assert.Equal(nodes.Node(new("V1", "+")), nodes.Node(new(resistor.Reference, "1")));
        Assert.Equal(nodes.Node(new("LED1", channel)), nodes.Node(new(resistor.Reference, "2")));
        Assert.NotEqual(nodes.Node(new("V1", "+")), nodes.Node(new("LED1", channel)));
        Assert.DoesNotContain(CircuitAnalysis.Warnings(views.Circuit, views.Catalog), w => w.Code == "LED_SIN_RESISTENCIA");
    }

    [Theory]
    [InlineData("R")]
    [InlineData("G")]
    [InlineData("B")]
    public void RGB_invertido_avisa_por_cada_canal(string channel)
    {
        var views = RgbCircuit(channel, inverted: true);
        var warnings = CircuitAnalysis.Warnings(views.Circuit, views.Catalog).Where(w => w.Code == "LED_INVERTIDO").ToList();
        Assert.Equal(3, warnings.Count);
        Assert.Equal(new[] { "B", "G", "R" }, warnings.Select(w => w.PinId).Order());
    }

    [Fact]
    public void Display_avisa_y_arregla_el_catodo_peligroso_sin_tocar_el_comun()
    {
        var views = new CircuitViews(Catalog());
        string supply = views.AddComponent("fuente_dc");
        string display = views.AddComponent("display");
        string protectedResistor = views.AddComponent("resistencia_330");
        views.Connect(new(supply, "+"), new(display, "3"));
        views.Connect(new(supply, "-"), new(display, "1"));
        views.Connect(new(supply, "-"), new(protectedResistor, "1"));
        views.Connect(new(protectedResistor, "2"), new(display, "10"));
        var warning = Assert.Single(CircuitAnalysis.Warnings(views.Circuit, views.Catalog), w => w.Code == "LED_SIN_RESISTENCIA");
        Assert.Equal("1", warning.PinId);

        Assert.Null(WarningFixes.Apply(views, warning));

        var nodes = CircuitAnalysis.Nodes(views.Circuit, views.Catalog);
        Assert.NotEqual(nodes.Node(new(supply, "-")), nodes.Node(new(display, "1")));
        Assert.Equal(nodes.Node(new(supply, "+")), nodes.Node(new(display, "3")));
        Assert.Equal(nodes.Node(new(protectedResistor, "2")), nodes.Node(new(display, "10")));
        Assert.DoesNotContain(CircuitAnalysis.Warnings(views.Circuit, views.Catalog), w => w.Code == "LED_SIN_RESISTENCIA");
    }

    [Theory]
    [InlineData(5, 12, true)]
    [InlineData(12, 12, false)]
    [InlineData(5, 5, false)]
    public void Fuentes_del_mismo_modelo_comparan_el_valor_de_cada_instancia(double first, double second, bool conflict)
    {
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc", Value: first));
        circuit.Components.Add(new("V2", "fuente_dc", Value: second));
        circuit.Connect(new("V1", "+"), new("V2", "+"));
        circuit.Connect(new("V1", "-"), new("V2", "-"));
        Assert.Equal(conflict, CircuitAnalysis.Warnings(circuit, TestCatalog.Create()).Any(w => w.Code == "FUENTES_ENFRENTADAS"));
    }

    [Fact]
    public void Arreglar_resuelve_la_tension_de_fuente_con_la_precedencia_del_simulador()
    {
        var catalog = TestCatalog.Create();
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc", Value: 3));
        Assert.Equal(3, WarningFixes.SupplyVolts(circuit, catalog));

        var source = catalog.Get("fuente_dc") with { Electrical = new(ElectricalModel.Supply, 12) };
        catalog = new(1, [source]);
        circuit.Components[0] = circuit.Components[0] with { Value = null };
        Assert.Equal(5, WarningFixes.SupplyVolts(circuit, catalog));
        Assert.DoesNotContain(CircuitAnalysis.Warnings(circuit, catalog), w => w.Code == "FUENTES_ENFRENTADAS");
    }

    [Theory]
    [InlineData(10, false, 560)]
    [InlineData(100, false, 470)]
    [InlineData(470, true, 47)]
    public void LED_quemado_recomienda_resistencia_adicional_segura_para_su_rama(double existingOhms, bool cathodeSide, double expected)
    {
        var circuit = new Circuit.Circuit();
        circuit.Components.Add(new("V1", "fuente_dc", Value: 12));
        circuit.Components.Add(new("V2", "fuente_dc", Value: 24));
        circuit.Components.Add(new("D1", "led_5mm_rojo"));
        circuit.Components.Add(new("R1", "resistencia_330", Value: existingOhms));
        circuit.Connect(new("V1", cathodeSide ? "-" : "+"), new("R1", "1"));
        circuit.Connect(new("R1", "2"), new("D1", cathodeSide ? "K" : "A"));
        circuit.Connect(new("V1", cathodeSide ? "+" : "-"), new("D1", cathodeSide ? "A" : "K"));
        circuit.Connect(new("V1", "-"), new("V2", "-"));
        using var live = new LiveSimulation(TestCatalog.Create());
        live.Set(circuit);
        var snapshot = live.Advance(0.01);
        Assert.True(snapshot.Converged);
        var burn = snapshot.Burns["D1"];
        Assert.Equal(expected, burn.MinOhms);
        Assert.True((12 - 1.8) / (existingOhms + burn.MinOhms) < burn.MaxAmps);

        circuit.Components[3] = circuit.Components[3] with { Value = existingOhms + burn.MinOhms };
        live.Set(circuit);
        var repaired = live.Advance(0.01);
        Assert.True(repaired.Converged);
        Assert.Equal(LedState.On, repaired.Leds["D1"].State);
        Assert.InRange(repaired.Current("D1"), 0.001, burn.MaxAmps);
        Assert.Empty(repaired.Burns);
    }
}
