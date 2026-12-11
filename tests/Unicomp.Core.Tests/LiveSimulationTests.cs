// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Vec3 = System.Numerics.Vector3;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class LiveSimulationTests
{
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    private static Ray Over(Hole hole) => new(Board.Position(hole).ToNumerics() + Vec3.UnitY * 0.2f, -Vec3.UnitY);

    private static Circuit.Circuit LedCircuit(bool withResistor, bool withButton = false)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("D1", "led_5mm_rojo"));
        PinRef feed = new("V1", "+");
        if (withButton)
        {
            c.Components.Add(new ComponentInstance("S1", "pulsador"));
            c.Connect(feed, new("S1", "1"));
            feed = new("S1", "2");
        }
        if (withResistor)
        {
            c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
            c.Connect(feed, new("R1", "1"));
            c.Connect(new("R1", "2"), new("D1", "A"));
        }
        else c.Connect(feed, new("D1", "A"));
        c.Connect(new("D1", "K"), new("V1", "-"));
        return c;
    }

    [Fact]
    public void Led_con_330_ohm_se_enciende_y_sin_resistencia_marca_sobrecorriente()
    {
        using var live = new LiveSimulation(TestCatalog.Create());
        live.Set(LedCircuit(withResistor: true));
        var snap = live.Advance(0.01);
        Assert.True(snap.Converged);
        Assert.Equal(LedState.On, snap.Leds["D1"].State);
        Assert.InRange(snap.Current("D1"), 9e-3, 11e-3);
        Assert.InRange(snap.Voltage(new PinRef("V1", "+"))!.Value, 4.99, 5.01);

        live.Set(LedCircuit(withResistor: false));
        Assert.Equal(LedState.Overload, live.Advance(LiveSimulation.StepSeconds).Leds["D1"].State);
        // Más de 1 ms por encima de los 20 mA: queda quemado (abierto, sin corriente) con sus cifras y la resistencia que le faltaba.
        var burnt = live.Advance(0.002);
        Assert.Equal(LedState.Burnt, burnt.Leds["D1"].State);
        Assert.InRange(burnt.Current("D1"), -1e-6, 1e-6);
        var burn = burnt.Burns["D1"];
        Assert.True(burn.Amps > 0.02);
        Assert.Equal(0.02, burn.MaxAmps);
        Assert.Equal(180, burn.MinOhms); // (5 − 1,8) / 20 mA = 160 → E12 siguiente
        Assert.StartsWith("D1 se quemó: ", burn.Message("D1"), StringComparison.Ordinal);
        Assert.EndsWith(" con un máximo de 20,00 mA; le falta la resistencia en serie (con 180 Ω serían 17,78 mA)", burn.Message("D1"), StringComparison.Ordinal);
        Assert.Equal(LedState.Burnt, live.Advance(0.1).Leds["D1"].State);
        live.Reset();
        Assert.Null(live.Snapshot);
        Assert.Equal(LedState.Overload, live.Advance(LiveSimulation.StepSeconds).Leds["D1"].State);
    }

    [Fact]
    public void Pulsador_abierto_apaga_y_cerrado_enciende()
    {
        var catalog = TestCatalog.Create();
        var circuit = LedCircuit(withResistor: true, withButton: true);
        using var live = new LiveSimulation(catalog);
        live.Set(circuit);
        Assert.Equal(LedState.Off, live.Advance(0.001).Leds["D1"].State);
        circuit.Components[2] = circuit.Components[2] with { Closed = true };
        live.Set(circuit);
        Assert.Equal(LedState.On, live.Advance(0.001).Leds["D1"].State);
    }

    [Fact]
    public void Hilo_aparte_avanza_el_tiempo_y_pausar_lo_detiene()
    {
        using var live = new LiveSimulation(TestCatalog.Create());
        live.Set(LedCircuit(withResistor: true));
        live.Run();
        Assert.True(live.Running);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((live.Snapshot?.Time ?? 0) < 0.02 && DateTime.UtcNow < deadline) Thread.Sleep(10);
        live.Pause();
        Assert.False(live.Running);
        Assert.InRange(live.Snapshot!.Time, 0.02, 10);
        Assert.Equal(LedState.On, live.Snapshot.Leds["D1"].State);
    }

    [Fact]
    public void Multimetro_mide_V_entre_huecos_I_por_la_rama_y_ohmios_parado()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 10)));
        s.Click(Over(new Hole("c", 10)));
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("c", 20)));
        s.Click(Over(new Hole("c", 20)));
        var supply = s.Views.AddComponent("fuente_dc");
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("top+", 5)));
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "-")), Terminal.Of(new Hole("top-", 5)));
        s.Views.Connect3D(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 10)));
        s.Views.Connect3D(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("e", 21)));
        s.Views.Connect3D(Terminal.Of(new Hole("a", 20)), Terminal.Of(new Hole("top-", 16)));
        s.ViewsChanged();
        s.Settle();
        Assert.Empty(s.Warnings);

        // Ohmios con la simulación parada entre los extremos de la resistencia.
        s.BeginMeasure();
        Assert.Equal(EditorMode.Measure, s.Mode);
        s.Click(Over(new Hole("b", 10)));
        s.Click(Over(new Hole("b", 14)));
        var r = s.Reading!;
        Assert.InRange(r.Ohms!.Value, 329, 331);
        Assert.InRange(r.Amps!.Value, -1e-6, 1e-6);

        // 5 V entre rieles y ≈10 mA por la resistencia tras medio segundo.
        s.Live.Advance(0.5);
        s.Click(Over(new Hole("top+", 10)));
        s.Click(Over(new Hole("top-", 10)));
        Assert.InRange(s.Reading!.Volts!.Value, 4.99, 5.01);
        s.Click(Over(new Hole("b", 10)));
        s.Click(Over(new Hole("b", 14)));
        Assert.InRange(s.Reading!.Amps!.Value, 9e-3, 11e-3);
        Assert.Contains("mA", s.Reading!.Text, StringComparison.Ordinal);
        Assert.Equal("10,00 mA", Measurement.Format(0.01, "A"));

        // La animación tiene corriente y tensión por cable; los cables de la fuente van de 5 V a 0 V.
        var flows = s.Flows().ToList();
        Assert.Equal(5, flows.Count);
        Assert.Contains(flows, f => f.Volts > 4.9f && MathF.Abs(f.Amps) > 9e-3f);
    }

    [Fact]
    public void Sonda_al_pasar_por_cable_o_pata_da_V_e_I_solo_con_instantanea()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 10)));
        s.Click(Over(new Hole("c", 10)));
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("c", 20)));
        s.Click(Over(new Hole("c", 20)));
        var supply = s.Views.AddComponent("fuente_dc");
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("top+", 5)));
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "-")), Terminal.Of(new Hole("top-", 5)));
        s.Views.Connect3D(Terminal.Of(new Hole("top+", 8)), Terminal.Of(new Hole("a", 10)));
        s.Views.Connect3D(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("e", 21)));
        s.Views.Connect3D(Terminal.Of(new Hole("a", 20)), Terminal.Of(new Hole("top-", 16)));
        s.ViewsChanged();
        s.Settle();
        string yellow = s.Views.Layout.Wires.Single(w => w.A == Terminal.Of(new Hole("e", 14))).Id;
        var middle = s.Wires().Single(w => w.Id == yellow).Route.At(0.5f).ToNumerics();
        var overWire = new Ray(middle + Vec3.UnitY * 0.2f, -Vec3.UnitY);

        // Sin instantánea no hay sonda, aunque el cable esté debajo.
        s.MoveCursor(overWire);
        Assert.Null(s.HoverProbe);

        s.Live.Advance(0.5);
        Assert.True(s.MoveCursor(overWire));
        var wire = s.HoverProbe!;
        Assert.InRange(wire.Amps!.Value, 9e-3, 11e-3);
        Assert.NotNull(wire.Volts);
        Assert.Contains(" V · ", wire.Text, StringComparison.Ordinal);
        Assert.EndsWith("mA", wire.Text, StringComparison.Ordinal);

        // La pata de la resistencia en c10 está a 5 V y lleva los mismos 10 mA; un hueco vacío no da nada.
        s.MoveCursor(Over(new Hole("c", 10)));
        var leg = s.HoverProbe!;
        Assert.InRange(leg.Volts!.Value, 4.9, 5.1);
        Assert.InRange(leg.Amps!.Value, 9e-3, 11e-3);
        s.MoveCursor(Over(new Hole("c", 40)));
        Assert.Null(s.HoverProbe);

        // Colocando una pieza el globo no estorba.
        s.BeginPlace("resistencia_330");
        s.MoveCursor(overWire);
        Assert.Null(s.HoverProbe);
    }

    [Fact]
    public void Avisos_con_icono_y_pulsador_que_se_alterna_con_clic()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("led_5mm_rojo");
        s.MoveCursor(Over(new Hole("c", 20)));
        s.Click(Over(new Hole("c", 20)));
        var supply = s.Views.AddComponent("fuente_dc");
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("a", 21)));
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "-")), Terminal.Of(new Hole("a", 20)));
        s.ViewsChanged();
        s.Settle();
        Assert.Contains(s.Warnings, w => w.Code == "LED_SIN_RESISTENCIA");
        var icon = Assert.Single(s.WarningIcons());
        Assert.Equal("LED1", icon.Reference);
        Assert.True(s.MoveCursor(new Ray(icon.Position + Vec3.UnitZ * 0.1f, -Vec3.UnitZ)));
        Assert.Contains("resistencia", s.HoverWarning, StringComparison.Ordinal);

        s.BeginPlace("pulsador");
        s.MoveCursor(Over(new Hole("c", 40)));
        s.Click(Over(new Hole("c", 40)));
        Assert.False(s.Views.Circuit.Component("S1").Closed);
        // El pulsador no alterna con el clic: se cierra mientras se aprieta (InteractionTests) y el Circuit no cambia.
        s.Click(Over(new Hole("c", 40)));
        Assert.False(s.Views.Circuit.Component("S1").Closed);
        Assert.Equal("colocar S1", s.Views.History.UndoLabel);
    }

    [Fact]
    public void Reanudar_tras_pausar_sigue_sin_esperar_el_tiempo_ya_simulado()
    {
        using var live = new LiveSimulation(TestCatalog.Create());
        live.Set(LedCircuit(withResistor: true));
        live.Advance(3);
        live.Run();
        var deadline = DateTime.UtcNow.AddSeconds(1.5);
        while (live.Snapshot!.Time < 3.02 && DateTime.UtcNow < deadline) Thread.Sleep(10);
        live.Pause();
        Assert.InRange(live.Snapshot!.Time, 3.02, 10);
    }

    [Fact]
    public async Task Set_copia_el_circuito_y_editar_mientras_se_construye_no_rompe()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330");
        using var live = new LiveSimulation(views.Catalog);

        var circuit = views.Circuit;
        live.Set(circuit);
        circuit.Components.Add(new ComponentInstance("X1", "led_5mm_rojo"));
        Assert.Null(live.Node(new PinRef("X1", "A")));
        Assert.NotNull(live.Node(new PinRef(r, "1")));

        string? led = null;
        for (int i = 0; i < 200; i++)
        {
            live.Set(views.Circuit);
            var build = Task.Run(() => live.Node(new PinRef(r, "1")));
            if (led is null) led = views.AddComponent("led_5mm_rojo");
            else { views.RemoveComponent(led); led = null; }
            Assert.NotNull(await build);
        }
    }

    [Fact]
    public void Mover_un_simbolo_no_reinicia_la_simulacion()
    {
        var s = new EditorSession(TestCatalog.Create());
        var r = s.Views.AddComponent("resistencia_330");
        s.ViewsChanged();
        s.Live.Advance(0.01);
        int electrical = s.Views.ElectricalVersion;
        s.Views.MoveSymbol(r, new Point2(0.5f, 0.5f));
        s.ViewsChanged();
        Assert.Equal(electrical, s.Views.ElectricalVersion);
        Assert.InRange(s.Live.Snapshot!.Time, 0.009, 0.011);
        s.Views.SetValue(r, 1000);
        s.ViewsChanged();
        Assert.Equal(electrical + 1, s.Views.ElectricalVersion);
        Assert.Null(s.Live.Snapshot);
    }

    [Fact]
    public void Multimetro_no_da_corriente_con_varias_ramas_entre_las_puntas()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
        c.Components.Add(new ComponentInstance("R2", "resistencia_330"));
        c.Components.Add(new ComponentInstance("D1", "led_5mm_rojo"));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "1"), new("R2", "1"));
        c.Connect(new("R1", "2"), new("R2", "2"));
        c.Connect(new("R1", "2"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("V1", "-"));
        using var live = new LiveSimulation(TestCatalog.Create());
        live.Set(c);
        live.Advance(0.001);
        var both = live.Measure(live.Node(new PinRef("R1", "1"))!.Value, live.Node(new PinRef("R1", "2"))!.Value);
        Assert.Null(both.Amps);
        Assert.True(both.SeveralBranches);
        Assert.Contains("varias ramas", both.Text, StringComparison.Ordinal);
        var one = live.Measure(live.Node(new PinRef("D1", "A"))!.Value, live.Node(new PinRef("D1", "K"))!.Value);
        Assert.InRange(one.Amps!.Value, 1e-3, 0.1);
        Assert.False(one.SeveralBranches);
    }
}
