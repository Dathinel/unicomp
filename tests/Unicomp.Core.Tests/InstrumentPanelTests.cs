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
using Unicomp.Core.Serialization;
using Unicomp.Core.Tests.Ngspice;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>Lo que necesitan los instrumentos de la App (ronda 2): el mando del estímulo, la rueda sobre un sensor, el cursor del inspector, las puntas del osciloscopio y del amperímetro y los avisos en marcha.</summary>
public class InstrumentPanelTests
{
    private static readonly ComponentCatalog Catalog = EstacionMeteoTests.Catalog;
    private static readonly SensorQuantity Light = new("Luz", "lx", 0, 100000, 10);
    private static readonly SensorQuantity Temperature = new("Temperatura", "°C", -40, 125, 25);
    private static readonly SensorQuantity Magnets = new("Imanes", "Hz", 0, 200, 0);

    private static Ray Down(Vec3 p) => new(p + Vec3.UnitY * 0.2f, -Vec3.UnitY);

    [Fact]
    public void El_mando_de_la_luz_es_logaritmico_y_el_de_la_temperatura_lineal()
    {
        Assert.True(SensorDial.IsLogarithmic(Light));
        Assert.False(SensorDial.IsLogarithmic(Temperature));
        Assert.False(SensorDial.IsLogarithmic(Magnets));
        Assert.Equal(0, SensorDial.ToDial(Light, 0));
        Assert.Equal(1, SensorDial.ToDial(Light, 100000), 9);
        // 300 lx queda hacia la mitad del mando, no pegado al cero como en uno lineal.
        Assert.InRange(SensorDial.ToDial(Light, 300), 0.45, 0.55);
        foreach (double lx in new[] { 0.0, 10, 300, 1000, 10000, 100000 }) Assert.Equal(lx, SensorDial.FromDial(Light, SensorDial.ToDial(Light, lx)), lx * 0.01);
        Assert.Equal(25, SensorDial.FromDial(Temperature, SensorDial.ToDial(Temperature, 25)));
        Assert.Equal(113.7, SensorDial.FromDial(Magnets, SensorDial.ToDial(Magnets, 113.7)));
        // Una muesca: el 2 % del rango lineal (3,3 °C) y nunca fuera del rango.
        Assert.Equal(28.3, SensorDial.Turn(Temperature, 25, 1), 9);
        Assert.Equal(125, SensorDial.Turn(Temperature, 124, 3));
        Assert.Equal(0, SensorDial.Turn(Magnets, 2, -1));
        Assert.True(SensorDial.Turn(Light, 300, 1) > 300);
    }

    /// <summary>LDR clavada en c40 a 3,3 V por una de 10 kΩ, con el ratón encima.</summary>
    private static (EditorSession Session, string Ldr) LdrScene()
    {
        var s = new EditorSession(Catalog);
        var over = Down(s.Board.Position(new Hole("c", 40)).ToNumerics());
        s.BeginPlace("LDR_GL5528");
        s.MoveCursor(over);
        s.Click(over);
        string ldr = s.Selected!;
        s.Cancel();
        s.MoveCursor(over);
        return (s, ldr);
    }

    [Fact]
    public void La_rueda_sobre_un_sensor_cambia_su_estimulo_en_caliente_y_al_salir_deja_un_paso_de_deshacer()
    {
        var (s, ldr) = LdrScene();
        Assert.True(Catalog.Get("LDR_GL5528").IsInteractive);
        Assert.Equal(ldr, s.HoverInteractive);
        double before = s.StimulusOf(ldr)!.Value;
        Assert.True(s.TurnHovered(5));
        double after = s.StimulusOf(ldr)!.Value;
        Assert.True(after > before);
        Assert.Null(s.Views.Circuit.Component(ldr).Stimulus);

        s.MoveCursor(Down(s.Board.Position(new Hole("j", 1)).ToNumerics()));
        Assert.Null(s.HoverInteractive);
        Assert.Equal(after, s.Views.Circuit.Component(ldr).Stimulus);
        Assert.Equal($"estímulo de {ldr}", s.Views.History.UndoLabel);
    }

    [Fact]
    public void El_deslizador_del_cursor_gira_el_trimmer_y_deja_el_paso_al_soltar()
    {
        var s = new EditorSession(Catalog);
        string ky = s.Views.AddComponent("KY-024");
        s.ViewsChanged();
        Assert.True(s.TurnTo(ky, 0.3, commit: false));
        Assert.Equal(0.3, s.PositionOf(ky), 9);
        Assert.Null(s.Views.Circuit.Component(ky).Position);
        Assert.True(s.TurnTo(ky, 0.62));
        Assert.Equal(0.62, s.Views.Circuit.Component(ky).Position!.Value, 9);
        Assert.Equal($"girar {ky}", s.Views.History.UndoLabel);
        Assert.False(s.TurnTo(s.Views.AddComponent("Resistencia_330"), 0.5));
    }

    [Fact]
    public void Una_punta_de_canal_va_al_osciloscopio_y_no_al_multimetro()
    {
        var s = new EditorSession(Catalog);
        s.ArmScope(1);
        Assert.Equal(EditorMode.Measure, s.Mode);
        Assert.Equal(1, s.ScopeArm);
        var pin = Terminal.Of(new PinRef("KY1", "DO"));
        s.Probe(pin);
        Assert.Equal(pin, s.ScopeProbes[1]);
        Assert.Null(s.ScopeArm);
        Assert.Null(s.ProbeA);
        // El siguiente clic ya es del multímetro; salir de Medir no suelta las sondas del osciloscopio y otro montaje sí.
        s.Probe(Terminal.Of(new Hole("c", 3)));
        Assert.NotNull(s.ProbeA);
        s.Cancel();
        Assert.Equal(pin, s.ScopeProbes[1]);
        s.Clear();
        Assert.All(s.ScopeProbes, Assert.Null);
        Assert.Throws<ArgumentOutOfRangeException>(() => s.ArmScope(4));
    }

    [Fact]
    public void El_amperimetro_mide_en_serie_con_un_pin_y_el_voltimetro_entre_dos_puntas()
    {
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k"], "V1.VCC R1.1", "R1.2 V1.GND");
        var assembly = new Assembly { Circuit = c };
        var s = new EditorSession(SpiceExportTests.Catalog, assembly);
        s.Live.Set(s.Views.Circuit);
        s.Live.Advance(0.01);
        s.BeginMeasure();
        s.Probe(Terminal.Of(new PinRef("R1", "1")));
        Assert.Equal(0.005, s.Meter(MeterFunction.Amps)!.Value!.Value, 6);
        s.Probe(Terminal.Of(new PinRef("R1", "2")));
        Assert.Equal(5, s.Meter(MeterFunction.VoltsDc)!.Value!.Value, 3);
        // Entre las dos puntas hay dos piezas (R1 y la pila): un amperímetro no sabe cuál medir.
        Assert.Equal("varias ramas", s.Meter(MeterFunction.Amps)!.Text);
    }

    [Fact]
    public void El_limite_de_corriente_del_operacional_se_avisa_en_marcha_y_en_el_icono()
    {
        // Seguidor del LM358 con la salida a masa: pide más de lo que da.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "U1 LM358"], "V1.VCC U1.8 U1.3", "V1.GND U1.4 U1.1 U1.2");
        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(c);
        var warning = Assert.Single(live.Advance(0.06).Warnings, w => w.Code == "SOBRECORRIENTE_SALIDA");
        Assert.Equal("U1", warning.ComponentId);
        Assert.Equal("1", warning.PinId);
        live.Reset();
        Assert.Empty(live.Snapshot?.Warnings ?? []);
    }
}
