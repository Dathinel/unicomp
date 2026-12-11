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
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>C3: pulsador mantenido, interruptor que alterna y potenciómetro por rueda escriben en <see cref="LiveSimulation"/> sin armar un Simulator nuevo; el deshacer llega en un solo paso.</summary>
public class InteractionTests
{
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    private static Ray Over(Hole hole) => new(Board.Position(hole).ToNumerics() + Vec3.UnitY * 0.2f, -Vec3.UnitY);

    /// <summary>Fuente de 5 V → interruptor o pulsador → 330 Ω → LED → masa, cableado pin a pin.</summary>
    private static Circuit.Circuit LedWithSwitch(string switchId)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("S1", switchId));
        c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
        c.Components.Add(new ComponentInstance("D1", "led_5mm_rojo"));
        c.Connect(new("V1", "+"), new("S1", "1"));
        c.Connect(new("S1", "2"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("V1", "-"));
        return c;
    }

    /// <summary>Por el mismo camino que el ratón: la pieza interactiva clavada con el clic en c40 (pin 1 en c40, el segundo terminal en <paramref name="second"/>), fuente, 330 Ω en c10-c14 y LED en c20-c21 (K en c20, A en c21), en serie: V+ → R1 → pieza → LED → V−.</summary>
    private static EditorSession Scene(string part, int second)
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace(part);
        s.MoveCursor(Over(new Hole("c", 40)));
        s.Click(Over(new Hole("c", 40)));
        var supply = s.Views.AddComponent("fuente_dc");
        s.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        s.Views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        s.Views.Connect3D(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new Hole("a", 10)));
        s.Views.Connect3D(Terminal.Of(new Hole("e", 14)), Terminal.Of(new Hole("e", 40)));
        s.Views.Connect3D(Terminal.Of(new Hole("e", second)), Terminal.Of(new Hole("e", 21)));
        s.Views.Connect3D(Terminal.Of(new Hole("a", 20)), Terminal.Of(new PinRef(supply, "-")));
        s.ViewsChanged();
        s.Settle();
        Assert.Empty(s.Warnings);
        return s;
    }

    /// <summary>Fuente de 5 V → 330 Ω → potenciómetro como reóstato (1 → cursor 2) → LED → masa.</summary>
    private static Circuit.Circuit LedWithPot()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
        c.Components.Add(new ComponentInstance("RV1", "potenciometro_10k"));
        c.Components.Add(new ComponentInstance("D1", "led_5mm_rojo"));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("RV1", "1"));
        c.Connect(new("RV1", "2"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("V1", "-"));
        return c;
    }

    [Fact]
    public void El_catalogo_dice_que_es_pulsador_interruptor_zumbador_o_interactivo()
    {
        var catalog = TestCatalog.Create();
        Assert.True(catalog.Get("pulsador").IsMomentary);
        Assert.True(catalog.Get("pulsador_6x6").IsMomentary);
        Assert.False(catalog.Get("interruptor").IsMomentary);
        Assert.True(catalog.Get("zumbador").IsBuzzer);
        Assert.True(catalog.Get("zumbador").IsTwoPinLoad);
        Assert.False(catalog.Get("fc-51").IsTwoPinLoad);
        Assert.All(new[] { "pulsador", "interruptor", "potenciometro_10k" }, id => Assert.True(catalog.Get(id).IsInteractive));
        Assert.False(catalog.Get("resistencia_330").IsInteractive);
    }

    [Fact]
    public void Pulsar_no_arma_un_simulador_nuevo_y_el_tiempo_sigue()
    {
        using var live = new LiveSimulation(TestCatalog.Create());
        live.Set(LedWithSwitch("pulsador"));
        Assert.Equal(LedState.Off, live.Advance(0.01).Leds["D1"].State);
        Assert.Equal(1, live.Rebuilds);

        live.SetClosed("S1", true);
        var pressed = live.Advance(0.01);
        Assert.Equal(LedState.On, pressed.Leds["D1"].State);
        Assert.InRange(pressed.Time, 0.019, 0.021);
        live.SetClosed("S1", false);
        Assert.Equal(LedState.Off, live.Advance(0.01).Leds["D1"].State);
        Assert.Equal(1, live.Rebuilds);

        // El circuito guardado lleva el estado en caliente: tras Reiniciar (rearmado) el interruptor sigue como se dejó.
        live.SetClosed("S1", true);
        live.Reset();
        Assert.Equal(LedState.On, live.Advance(0.01).Leds["D1"].State);
        Assert.Equal(2, live.Rebuilds);
    }

    [Fact]
    public void Girar_el_potenciometro_cambia_el_brillo_sin_rearmar()
    {
        using var live = new LiveSimulation(TestCatalog.Create());
        live.Set(LedWithPot());
        float middle = live.Advance(0.01).Leds["D1"].Brightness;
        live.SetPosition("RV1", 0);
        float bright = live.Advance(0.01).Leds["D1"].Brightness;
        live.SetPosition("RV1", 1);
        float dim = live.Advance(0.01).Leds["D1"].Brightness;
        Assert.True(bright > middle && middle > dim, $"brillo {bright} / {middle} / {dim}");
        Assert.InRange(bright, 0.4f, 0.6f); // (5 − 1,8) / 330 ≈ 9,7 mA de 20
        Assert.Equal(1, live.Rebuilds);
    }

    [Fact]
    public void Pulsador_mantenido_cierra_en_caliente_y_no_deja_paso_de_deshacer()
    {
        var s = Scene("pulsador", 42);
        s.Live.Advance(0.01);
        int rebuilds = s.Live.Rebuilds;
        string? undo = s.Views.History.UndoLabel;

        var ray = Over(new Hole("c", 41));
        s.MoveCursor(ray);
        Assert.Equal("S1", s.HoverInteractive);
        s.PressAt(ray, new Point2(10, 10));
        Assert.Equal("S1", s.HeldSwitch);
        Assert.Equal(LedState.On, s.Live.Advance(0.01).Leds["LED1"].State);
        Assert.True(s.ReleaseAt(ray, new Point2(10, 10)));
        Assert.Null(s.HeldSwitch);
        Assert.Equal(LedState.Off, s.Live.Advance(0.01).Leds["LED1"].State);
        Assert.False(s.Views.Circuit.Component("S1").Closed);
        Assert.Equal(undo, s.Views.History.UndoLabel);
        Assert.Equal(rebuilds, s.Live.Rebuilds);
        Assert.InRange(s.Live.Snapshot!.Time, 0.029, 0.031);
    }

    [Fact]
    public void Interruptor_alterna_con_el_clic_en_un_paso_de_deshacer_sin_volver_a_t_cero()
    {
        var s = Scene("interruptor", 42);
        s.Live.Advance(0.01);
        int rebuilds = s.Live.Rebuilds;

        var ray = Over(new Hole("c", 41));
        s.MoveCursor(ray);
        s.PressAt(ray, new Point2(10, 10));
        Assert.Null(s.HeldSwitch);
        s.ReleaseAt(ray, new Point2(10, 10));
        Assert.True(s.Views.Circuit.Component("S1").Closed);
        Assert.Equal("cerrar S1", s.Views.History.UndoLabel);
        Assert.Equal(rebuilds, s.Live.Rebuilds);
        Assert.Equal(LedState.On, s.Live.Advance(0.01).Leds["LED1"].State);
        Assert.InRange(s.Live.Snapshot!.Time, 0.019, 0.021);

        s.Undo();
        Assert.False(s.Views.Circuit.Component("S1").Closed);
        Assert.Equal(LedState.Off, s.Live.Advance(0.01).Leds["LED1"].State);
    }

    [Fact]
    public void Rueda_sobre_el_potenciometro_gira_en_caliente_y_al_cerrar_deja_un_solo_paso_de_deshacer()
    {
        var s = Scene("potenciometro_10k", 41);
        float middle = s.Live.Advance(0.01).Leds["LED1"].Brightness;
        int rebuilds = s.Live.Rebuilds;

        var ray = Over(new Hole("c", 41));
        s.MoveCursor(ray);
        Assert.Equal("RV1", s.HoverInteractive);
        for (int i = 0; i < 4; i++) Assert.True(s.TurnHovered(1));
        Assert.Equal(0.7, s.PositionOf("RV1"), 9);
        Assert.Null(s.Views.Circuit.Component("RV1").Position);
        Assert.True(s.Live.Advance(0.01).Leds["LED1"].Brightness < middle);

        Assert.True(s.CommitTurn());
        Assert.False(s.CommitTurn());
        Assert.Equal(0.7, s.Views.Circuit.Component("RV1").Position!.Value, 9);
        Assert.Equal("girar RV1", s.Views.History.UndoLabel);
        Assert.Equal(rebuilds, s.Live.Rebuilds);
        Assert.NotNull(s.Live.Snapshot);

        s.Undo();
        Assert.Null(s.Views.Circuit.Component("RV1").Position);
        Assert.Equal(0.5, s.PositionOf("RV1"));

        // Sin potenciómetro bajo el ratón la rueda no es suya (la App acerca la cámara).
        s.MoveCursor(Over(new Hole("j", 1)));
        Assert.Null(s.HoverInteractive);
        Assert.False(s.TurnHovered(1));
    }

    [Fact]
    public void Salir_del_potenciometro_cierra_el_giro_como_un_paso_de_deshacer()
    {
        var s = Scene("potenciometro_10k", 41);
        s.Live.Advance(0.01);
        var ray = Over(new Hole("c", 41));
        s.MoveCursor(ray);
        Assert.Equal("RV1", s.HoverInteractive);
        Assert.True(s.TurnHovered(1));
        Assert.Null(s.Views.Circuit.Component("RV1").Position); // el giro sigue en caliente

        // El ratón se va al vacío sin CommitTurn explícito: el paso de deshacer se cierra igual.
        s.MoveCursor(Over(new Hole("j", 1)));
        Assert.Null(s.HoverInteractive);
        Assert.Equal(0.55, s.Views.Circuit.Component("RV1").Position!.Value, 9);
        Assert.Equal("girar RV1", s.Views.History.UndoLabel);
    }

    [Fact]
    public void Guardar_con_giro_pendiente_guarda_la_posicion_girada()
    {
        var s = Scene("potenciometro_10k", 41);
        s.Live.Advance(0.01);
        int rebuilds = s.Live.Rebuilds;
        s.MoveCursor(Over(new Hole("c", 41)));
        for (int i = 0; i < 4; i++) Assert.True(s.TurnHovered(1));

        using var file = new MemoryStream();
        s.Save(file, null);
        file.Position = 0;
        Assert.Equal(0.7, UnicompFile.Load(file).Circuit.Component("RV1").Position!.Value, 9);
        Assert.Equal("girar RV1", s.Views.History.UndoLabel);
        Assert.False(s.CommitTurn());
        Assert.Equal(rebuilds, s.Live.Rebuilds);
        Assert.InRange(s.Live.Advance(0.01).Time, 0.019, 0.021);
        s.Undo();
        Assert.Null(s.Views.Circuit.Component("RV1").Position);
    }

    [Fact]
    public void Deshacer_con_giro_pendiente_deshace_solo_el_giro_y_permite_rehacerlo()
    {
        var s = Scene("potenciometro_10k", 41);
        string? previousUndo = s.Views.History.UndoLabel;
        s.MoveCursor(Over(new Hole("c", 41)));
        for (int i = 0; i < 4; i++) Assert.True(s.TurnHovered(1));

        s.Undo();

        Assert.Equal(previousUndo, s.Views.History.UndoLabel);
        Assert.Equal("girar RV1", s.Views.History.RedoLabel);
        Assert.Null(s.Views.Circuit.Component("RV1").Position);
        Assert.Equal(0.5, s.PositionOf("RV1"));
        Assert.False(s.CommitTurn());
        s.Redo();
        Assert.Equal(0.7, s.PositionOf("RV1"), 9);
        s.Undo();
        Assert.Equal(0.5, s.PositionOf("RV1"));
    }

    [Fact]
    public void Abrir_con_giro_pendiente_no_modifica_la_misma_referencia_del_otro_montaje()
    {
        var s = Scene("potenciometro_10k", 41);
        var original = s.Views;
        string? previousUndo = original.History.UndoLabel;
        s.MoveCursor(Over(new Hole("c", 41)));
        Assert.True(s.TurnHovered(1));
        var other = new EditorSession(TestCatalog.Create());
        other.Views.AddComponent("potenciometro_10k");
        other.Views.SetPosition("RV1", 0.2);
        using var file = new MemoryStream();
        other.Save(file, null);
        string expected = other.Views.Snapshot;
        file.Position = 0;

        s.Load(file);

        Assert.Equal(expected, s.Views.Snapshot);
        Assert.Equal(0.2, s.PositionOf("RV1"));
        Assert.False(s.Views.History.CanUndo);
        Assert.False(s.CommitTurn());
        Assert.Null(original.Circuit.Component("RV1").Position);
        Assert.Equal(previousUndo, original.History.UndoLabel);
    }

    [Fact]
    public void Abrir_con_giro_pendiente_sin_la_referencia_no_lanza()
    {
        var s = Scene("potenciometro_10k", 41);
        s.MoveCursor(Over(new Hole("c", 41)));
        Assert.True(s.TurnHovered(1));
        var other = new EditorSession(TestCatalog.Create());
        other.Views.AddComponent("resistencia_330");
        using var file = new MemoryStream();
        other.Save(file, null);
        string expected = other.Views.Snapshot;
        file.Position = 0;

        s.Load(file);

        Assert.Equal(expected, s.Views.Snapshot);
        Assert.False(s.Views.History.CanUndo);
        Assert.False(s.CommitTurn());
    }

    [Fact]
    public void Rehacer_con_giro_pendiente_confirma_el_giro_y_descarta_la_rama_anterior()
    {
        var s = Scene("potenciometro_10k", 41);
        s.Views.SetPosition("RV1", 0.2);
        s.Undo();
        Assert.True(s.Views.History.CanRedo);
        s.MoveCursor(Over(new Hole("c", 41)));
        Assert.True(s.TurnHovered(1));

        s.Redo();

        Assert.Equal(0.55, s.Views.Circuit.Component("RV1").Position!.Value, 9);
        Assert.Equal("girar RV1", s.Views.History.UndoLabel);
        Assert.False(s.Views.History.CanRedo);
        Assert.False(s.CommitTurn());
        s.Undo();
        Assert.Null(s.Views.Circuit.Component("RV1").Position);
    }

    [Fact]
    public void Nuevo_con_giro_pendiente_descarta_el_giro_sin_editar_el_montaje_original()
    {
        var s = Scene("potenciometro_10k", 41);
        var original = s.Views;
        string? previousUndo = original.History.UndoLabel;
        s.MoveCursor(Over(new Hole("c", 41)));
        Assert.True(s.TurnHovered(1));

        s.Clear();

        Assert.Empty(s.Views.Circuit.Components);
        Assert.False(s.Views.History.CanUndo);
        Assert.False(s.CommitTurn());
        Assert.Null(original.Circuit.Component("RV1").Position);
        Assert.Equal(previousUndo, original.History.UndoLabel);
    }

    [Theory]
    [InlineData("guardar")]
    [InlineData("deshacer")]
    [InlineData("rehacer")]
    public void Las_fronteras_sueltan_el_pulsador_sin_dejar_un_paso_de_deshacer(string boundary)
    {
        var s = Scene("pulsador", 42);
        if (boundary == "rehacer")
        {
            s.Views.SetClosed("S1", true);
            s.Undo();
        }
        string? undo = s.Views.History.UndoLabel;
        string? redo = s.Views.History.RedoLabel;
        var ray = Over(new Hole("c", 41));
        s.PressAt(ray, new Point2(10, 10));
        Assert.Equal("S1", s.HeldSwitch);
        Assert.Equal(LedState.On, s.Live.Advance(0.01).Leds["LED1"].State);

        using var file = new MemoryStream();
        switch (boundary)
        {
            case "guardar": s.Save(file, null); break;
            case "deshacer": s.Undo(); break;
            case "rehacer": s.Redo(); break;
        }

        Assert.Null(s.HeldSwitch);
        Assert.Equal(boundary == "rehacer", s.Views.Circuit.Component("S1").Closed);
        Assert.Equal(boundary == "rehacer" ? LedState.On : LedState.Off, s.Live.Advance(0.01).Leds["LED1"].State);
        if (boundary == "guardar")
        {
            Assert.Equal(undo, s.Views.History.UndoLabel);
            file.Position = 0;
            Assert.False(UnicompFile.Load(file).Circuit.Component("S1").Closed);
        }
        else if (boundary == "deshacer") Assert.Equal(undo, s.Views.History.RedoLabel);
        else Assert.Equal(redo, s.Views.History.UndoLabel);
    }

    [Fact]
    public void Abrir_suelta_el_pulsador_sin_abrir_la_misma_referencia_del_otro_montaje()
    {
        var s = Scene("pulsador", 42);
        var other = new EditorSession(TestCatalog.Create());
        other.Views.AddComponent("interruptor");
        other.Views.SetClosed("S1", true);
        using var file = new MemoryStream();
        other.Save(file, null);
        file.Position = 0;
        s.PressAt(Over(new Hole("c", 41)), new Point2(10, 10));
        Assert.Equal("S1", s.HeldSwitch);

        s.Load(file);

        Assert.Null(s.HeldSwitch);
        Assert.True(s.Views.Circuit.Component("S1").Closed);
        Assert.False(s.Views.History.CanUndo);
    }

    [Fact]
    public void Resistencia_por_encima_de_su_potencia_y_zumbador_con_consumo()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc", Value: 12));
        c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
        c.Components.Add(new ComponentInstance("BZ1", "zumbador"));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("V1", "-"));
        c.Connect(new("V1", "+"), new("BZ1", "+"));
        c.Connect(new("BZ1", "-"), new("V1", "-"));
        using var live = new LiveSimulation(TestCatalog.Create());
        live.Set(c);
        var snap = live.Advance(0.001);
        Assert.Contains("R1", snap.Overheated); // 12² / 330 = 0,44 W > 0,25
        Assert.InRange(snap.Current("BZ1"), 0.07, 0.075); // 12 V sobre 5 V / 30 mA = 167 Ω

        c.Components[0] = c.Components[0] with { Value = 5 };
        live.Set(c);
        snap = live.Advance(0.001);
        Assert.DoesNotContain("R1", snap.Overheated);
        Assert.InRange(snap.Current("BZ1"), 0.029, 0.031);
    }

    [Fact]
    public void El_paso_y_la_velocidad_se_aplican()
    {
        using var live = new LiveSimulation(TestCatalog.Create()) { Step = 1e-3 };
        live.Set(LedWithSwitch("interruptor"));
        Assert.InRange(live.Advance(0.01).Time, 0.0099, 0.0101);

        live.Speed = 0.1;
        live.Run();
        Thread.Sleep(400);
        live.Pause();
        Assert.InRange(live.Snapshot!.Time - 0.01, 0.005, 0.2);
        Assert.False(live.Slow);
    }
}
