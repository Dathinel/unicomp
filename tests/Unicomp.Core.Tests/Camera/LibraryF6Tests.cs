// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Audio;
using Unicomp.Core.Camera;
using Unicomp.Core.Circuit;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Xunit.Abstractions;
using Circ = Unicomp.Core.Circuit.Circuit;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests.Camera;

/// <summary>Las piezas de F6 de la biblioteca (build\electrico.json → catalogo.json): lo que dicen de la cámara, del micrófono y del marcador.</summary>
public sealed class LibraryF6Tests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Webcam_720p", 1280, 720, 55)]
    [InlineData("Webcam_1080p_anillo", 1920, 1080, 78)]
    public void La_webcam_trae_su_lente_y_su_sensor_con_el_campo_de_vision_de_su_hoja(string id, int width, int height, double diagonalDegrees)
    {
        var def = F6Catalog.Catalog.Get(id);
        var card = Assert.IsType<Catalog.CameraCard>(def.Electrical.Camera);
        var spec = card.ToSpec();
        Assert.Equal((width, height), (spec.Width, spec.Height));
        // Píxeles casi cuadrados: el sensor y la resolución guardan la misma proporción (las cifras de la hoja llevan tres cifras).
        Assert.InRange(spec.Fy / spec.Fx, 0.995, 1.005);
        double diagonal = 2 * Math.Atan(Math.Sqrt(spec.SensorWidthMm * spec.SensorWidthMm + spec.SensorHeightMm * spec.SensorHeightMm) / (2 * spec.FocalMm)) * 180 / Math.PI;
        output.WriteLine($"{id}: {spec.HorizontalFovDegrees:0.0}° horizontal, {diagonal:0.0}° en diagonal, fx = {spec.Fx:0.0} px");
        Assert.Equal(diagonalDegrees, diagonal, 0.7);
        // La óptica es el pivote «optica» del modelo.
        Assert.Contains(def.Pivots!, p => p.Name == card.Lens);
    }

    [Fact]
    public void La_pose_de_la_webcam_colocada_sale_del_pivote_de_su_optica()
    {
        var def = F6Catalog.Catalog.Get("Webcam_720p");
        var card = def.Electrical.Camera!;
        var lens = def.Pivots!.Single(p => p.Name == card.Lens).Position;
        var world = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(0.10f, 0.30f, 0.05f);
        var pose = CameraPose.OfPart(world, new Vec3(lens.X, lens.Y, lens.Z), card.ForwardVector(), card.UpVector());
        // Mira hacia abajo desde la lente, 27,3 mm por debajo del origen de la pieza.
        Assert.Equal(0.30f + lens.Y, pose.Position.Y, 4);
        Assert.Equal(-1f, pose.Forward.Y, 4);
        Assert.Equal(0.10f, pose.Position.X, 3);
    }

    [Fact]
    public void El_marcador_es_una_tarjeta_sin_pines_con_su_masa()
    {
        var def = F6Catalog.Catalog.Get("Marcador_ArUco_4x4_id7");
        Assert.Empty(def.Pins);
        Assert.Equal(2, def.Mechanical!.MassGrams);
        Assert.Equal(60, def.SizeMm![0], 0.5);
    }

    private static (Circ Circuit, SimulationSnapshotNodes Nodes) MicInCircuit()
    {
        var c = new Circ();
        c.Components.Add(new ComponentInstance("V1", "Fuente_12V_5A"));
        c.Components.Add(new ComponentInstance("PS1", "Buck_LM2596", 3.3));
        c.Components.Add(new ComponentInstance("MK1", "Microfono_MAX4466"));
        c.Connect(new("V1", "+V1"), new("PS1", "IN+"));
        c.Connect(new("V1", "-V1"), new("PS1", "IN-"));
        c.Connect(new("PS1", "OUT+"), new("MK1", "VCC"));
        c.Connect(new("PS1", "OUT-"), new("MK1", "GND"));
        c.Connect(new("PS1", "OUT-"), new("V1", "-V1"));
        return (c, default);
    }

    private readonly record struct SimulationSnapshotNodes;

    [Fact]
    public void El_microfono_del_catalogo_esta_a_VCC_entre_2_en_silencio_y_oye_la_fuente_con_su_sensibilidad()
    {
        var (circuit, _) = MicInCircuit();
        var sim = CircuitAnalysis.Simulation(circuit, F6Catalog.Catalog);
        var mic = Assert.IsType<Microphone>(sim.Elements["MK1"]);
        int vcc = sim.Nodes.Node(new("MK1", "VCC")), output_ = sim.Nodes.Node(new("MK1", "OUT"));
        for (int i = 0; i < 400; i++) sim.Simulator.Step(1e-4);
        double rail = sim.Simulator.Voltage(vcc);
        Assert.InRange(rail, 3.2, 3.4);
        Assert.Equal(rail / 2, sim.Simulator.Voltage(output_), 0.01);
        mic.Source = new SignalSource(AudioWave.Sine, 500, 94);
        var volts = new List<double>();
        for (int i = 0; i < 4000; i++)
        {
            sim.Simulator.Step(1e-4);
            if (i >= 400) volts.Add(sim.Simulator.Voltage(output_));
        }

        double peak = volts.Max() - volts.Average();
        output.WriteLine($"MAX4466 a 94 dB, 500 Hz: VCC {rail:0.000} V, polarización {volts.Average():0.000} V, pico {peak * 1000:0} mV");
        Assert.Equal(1.414 * 0.0063 * 25, peak, 0.01);
        Assert.Equal(rail / 2, volts.Average(), 0.01);
    }
}
