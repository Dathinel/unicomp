// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text;
using Unicomp.Core.Animation;
using Unicomp.Core.Circuit;
using Unicomp.Core.Devices;
using Unicomp.Core.Editor;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Tests.Devices;
using Unicomp.Core.Warnings;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests.Animation;

/// <summary>
/// Revisión ucreva2 de A2 (Devin, 22-nov) y lo que A2 había dejado fuera: la toma guarda también lo que pintan los dispositivos (el ángulo
/// de los servos, las pantallas) y los avisos; una toma que ya no encaja no se guarda; el archivo hostil no pide memoria sin tope; la física
/// y los pines con «.» se conservan; la simulación suelta la toma al cambiar de circuito y los instrumentos leen lo que se pinta.
/// </summary>
public class SimulationTakeReviewTests
{
    private static PinRef Pin(string text) => new(text.Split('.')[0], text.Split('.')[1]);

    /// <summary>Una resistencia suelta: un circuito con nodos para grabar instantáneas de verdad.</summary>
    private static (EditorSession Session, LiveSimulation Live, string Reference) Resistor()
    {
        var s = new EditorSession(TestCatalog.Create());
        string r = s.Views.AddComponent("resistencia_330", free3D: new GVec(0, 0, 0));
        s.Live.Set(s.Views.Circuit);
        return (s, s.Live, r);
    }

    [Fact]
    public void A_take_that_no_longer_fits_the_circuit_is_not_kept_as_a_dead_track()
    {
        var (s, live, r) = Resistor();
        using var _ = live;
        var take = new SimulationTake();
        take.Add(live.Advance(0.02));
        take.Add(live.Advance(0.02));
        // Mientras grababa se añadió una pieza y un cable (otros nodos): la toma no se guarda (antes quedaba una pista que nunca se veía).
        var r2 = s.Views.AddComponent("resistencia_330", free3D: new GVec(0.05f, 0, 0));
        s.Views.Connect3D(Nets.Terminal.Of(new PinRef(r, "2")), Nets.Terminal.Of(new PinRef(r2, "1")));
        Assert.Null(AnimationGenerator.AddTake(s, take, 0));
        Assert.Null(s.Views.Assembly.Animation);
        Assert.DoesNotContain(s.Views.Assembly.Mechanics.Files.Keys, k => k.StartsWith(AnimationGenerator.TakeFolder, StringComparison.Ordinal));
    }

    [Fact]
    public void A_hostile_name_length_is_refused_without_asking_for_gigabytes()
    {
        using var memory = new MemoryStream();
        using (var w = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Encoding.ASCII.GetBytes("UCTK"));
            w.Write(2);
            w.Write(1.0 / 60);
            w.Write(1.0);
            w.Write(1);
            w.Write(1);
            w.Write(int.MaxValue);
        }
        Assert.Throws<InvalidDataException>(() => SimulationTake.Read(memory.ToArray()));
    }

    [Fact]
    public void Pins_with_dots_warnings_and_device_visuals_come_back_the_same_and_an_unchanged_screen_is_stored_once()
    {
        var (_, live, r) = Resistor();
        using var _l = live;
        var warning = new CircuitWarning("SOBRECORRIENTE_PIEZA", r, "R1 se calienta", Severity.Warning, "1");
        var screen = new DeviceFramebuffer(2, 1, [1, 2, 3, 255, 4, 5, 6, 255]);
        var take = new SimulationTake();
        for (int i = 0; i < 4; i++)
        {
            var snap = live.Advance(0.02) with { PinCurrents = new Dictionary<PinRef, double> { [new PinRef(r, "a.b")] = 0.001 * i } };
            snap = snap with { Warnings = i >= 2 ? [warning] : [] };
            var visual = new DeviceVisual(new Dictionary<string, double> { ["angle"] = 10.0 * i }, "hola", screen);
            Assert.True(take.Add(snap, null, [("D1", "ssd1306", visual)]));
        }
        long bytes = take.ApproxBytes;
        Assert.InRange(bytes, 8, 8 + 4 * 400);

        foreach (var t in new[] { take, SimulationTake.Read(take.Write()) })
        {
            var at = t.Duration;
            var s3 = t.SnapshotAt(at, live.Snapshot!.Nodes)!;
            Assert.Equal(0.003, s3.PinCurrents[new PinRef(r, "a.b")], 6);
            Assert.Equal([warning], s3.Warnings);
            Assert.Empty(t.SnapshotAt(0, live.Snapshot!.Nodes)!.Warnings);
            var (component, device, shown) = Assert.Single(t.VisualsAt(at));
            Assert.Equal(("D1", "ssd1306"), (component, device));
            Assert.Equal(30, shown.Values["angle"]);
            Assert.Equal("hola", shown.Text);
            Assert.Equal(screen.Rgba, shown.Framebuffer!.Rgba);
            Assert.Equal(10, Assert.Single(t.VisualsAt(0.025)).Visual.Values["angle"]);
        }
    }

    [Fact]
    public void A_servo_in_the_live_simulation_leaves_its_angle_in_the_take_and_the_replay_gives_it_back()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "Bateria_9V_clip", 5));
        c.Components.Add(new ComponentInstance("M1", "Servo_SG90"));
        c.Connect(Pin("V1.VCC"), Pin("M1.+"));
        c.Connect(Pin("V1.GND"), Pin("M1.-"));
        using var live = new LiveSimulation(F4Catalog.Catalog);
        live.Set(c);
        var take = new SimulationTake();
        for (int i = 0; i < 3; i++) take.Add(live.Advance(0.02), null, live.DeviceVisuals());
        var recorded = Assert.Single(live.DeviceVisuals(), v => v.Component == "M1");
        Assert.True(recorded.Visual.Values.ContainsKey("angle"));

        var replayed = SimulationTake.Read(take.Write()).VisualsAt(take.Duration);
        live.ReplayVisuals = replayed;
        Assert.Same(replayed, live.DeviceVisuals());
        Assert.Equal(recorded.Visual.Values["angle"], Assert.Single(live.DeviceVisuals(), v => v.Component == "M1").Visual.Values["angle"]);
    }

    [Fact]
    public void The_physics_is_held_when_a_state_comes_without_frames()
    {
        var (_, live, _) = Resistor();
        using var _l = live;
        var frame = Rigid.Translation(new Unicomp.Core.Cad.Kernel.Point3d(1, 2, 3));
        var take = new SimulationTake();
        take.Add(live.Advance(0.02), new Dictionary<string, Rigid> { ["CAJA"] = frame, ["BASE"] = Rigid.Identity });
        take.Add(live.Advance(0.02));
        take.Add(live.Advance(0.02), new Dictionary<string, Rigid> { ["BASE"] = Rigid.Translation(new Unicomp.Core.Cad.Kernel.Point3d(0, -1, 0)) });
        // Antes, el estado sin marcos devolvía null y las piezas saltaban a sus Poses; y a la CAJA, sin marco en el tercero, le pasaba lo mismo.
        foreach (var t in new[] { take, SimulationTake.Read(take.Write()) })
        {
            Assert.Equal(2, t.FramesAt(0.025)!["CAJA"].T.Y, 5);
            Assert.Equal(2, t.FramesAt(t.Duration)!["CAJA"].T.Y, 5);
            Assert.Equal(-1, t.FramesAt(t.Duration)!["BASE"].T.Y, 5);
        }
    }

    [Fact]
    public void Setting_another_circuit_drops_the_replay_and_the_meter_reads_what_is_shown()
    {
        var (s, live, r) = Resistor();
        using var _l = live;
        var snap = live.Advance(0.02);
        var recorded = snap with { PinCurrents = new Dictionary<PinRef, double> { [new PinRef(r, "1")] = 0.042 } };
        live.Replay = recorded;
        live.ReplayVisuals = [];
        // Lo que se pinta (la toma) y lo que mide el amperímetro en serie con el pin son lo mismo.
        Assert.Equal(0.042, live.ReadAmps(new PinRef(r, "1")).Value!.Value, 9);
        live.Set(s.Views.Circuit);
        Assert.Null(live.Replay);
        Assert.Null(live.ReplayVisuals);
    }

    /// <summary>
    /// La toma guarda el LED de la placa de los micros (D13, GP25, G2, el WL_GPIO0 de la Pico W) en cada estado y la reproducción lo devuelve
    /// igual, antes y después de escribirla.
    /// </summary>
    [Fact]
    public void A_take_keeps_and_replays_the_board_LEDs()
    {
        var (_, live, _) = Resistor();
        using var _live = live;
        var take = new SimulationTake();
        string[][] lit = [["U1"], [], ["U1", "U2"], ["U2"]];
        var times = new List<double>();
        foreach (var on in lit)
        {
            var snap = live.Advance(0.02) with { BoardLeds = on.ToHashSet(StringComparer.Ordinal) };
            Assert.True(take.Add(snap));
            times.Add(snap.Time);
        }
        var nodes = live.Snapshot!.Nodes;
        foreach (var t in new[] { take, SimulationTake.Read(take.Write()) })
            for (int i = 0; i < lit.Length; i++)
                Assert.Equal(lit[i].Order(StringComparer.Ordinal), t.SnapshotAt(times[i] - times[0], nodes)!.BoardLeds.Order(StringComparer.Ordinal));
    }

    /// <summary>Una toma de antes (versión 2, sin el LED de la placa) se sigue leyendo: sus estados vuelven sin LED de placa.</summary>
    [Fact]
    public void An_old_take_without_board_LEDs_still_reads()
    {
        using var memory = new MemoryStream();
        using (var w = new BinaryWriter(memory, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Encoding.ASCII.GetBytes("UCTK"));
            w.Write(2);
            w.Write(1.0 / 60);
            w.Write(1.0);
            w.Write(0);                                   // nodos
            for (int i = 0; i < 6; i++) w.Write(0);       // corrientes, pines, LED, calientes, piezas, textos
            w.Write(0);                                   // avisos
            w.Write(0);                                   // pantallas
            w.Write(1);                                   // un estado
            w.Write(0.5);
            w.Write(true);
            for (int i = 0; i < 3; i++) w.Write(0);       // tensiones, corrientes, por pin
            w.Write(0);                                   // LED (estados)
            w.Write(0);                                   // LED (brillo)
            for (int i = 0; i < 4; i++) w.Write(0);       // calientes, poses, avisos, dispositivos
        }
        var take = SimulationTake.Read(memory.ToArray());
        Assert.Equal(1, take.Count);
        Assert.Equal(0.5, take.LastTime);
    }
}
