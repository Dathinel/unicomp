// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.CompilerServices;
using Unicomp.Core.Audio;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Editor;
using Unicomp.Core.Simulation;
using Unicomp.Core.Tests.Camera;
using Unicomp.Core.Tests.Cosim;
using Unicomp.Core.Tests.Devices;
using Circ = Unicomp.Core.Circuit.Circuit;

namespace Unicomp.Core.Tests.Audio;

/// <summary>Revisión de F6 (Gemini, 20-nov): hallazgos 8, 9, 11 y 12 del motor de audio y de las fuentes.</summary>
public sealed class AudioReviewTests
{
    private sealed class Fixed(double hertz) : ISoundEmitter
    {
        public double SoundFrequency => hertz;

        public double SoundDuty => 0.5;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Use(AudioEngine engine)
    {
        var first = new Fixed(440);
        engine.Advance(0.001, [first]);
        return new WeakReference(first);
    }

    [Fact]
    public void Hallazgo_8_el_emisor_sustituido_por_otro_ya_no_queda_retenido()
    {
        var engine = new AudioEngine(new MemoryAudioSink());
        var old = Use(engine);
        // Se quita un zumbador que sonaba y se pone otro: la cuenta de emisores no baja.
        // (el nuevo está callado: los callados no tienen fase, y la cuenta de fases no sube)
        engine.Advance(0.002, [new Fixed(0)]);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(old.IsAlive, "el motor sigue reteniendo el emisor que ya no está");
    }

    private static Circ MicCircuit()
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
        return c;
    }

    [Fact]
    public void Hallazgo_9_pausar_entrega_el_bloque_a_medias()
    {
        var sink = new MemoryAudioSink();
        using var live = new LiveSimulation(F6Catalog.Catalog) { Audio = new AudioEngine(sink) };
        live.Set(MicCircuit());
        live.Advance(0.0105);
        live.Pause();
        Assert.Equal(live.Audio!.Samples, sink.Count);
    }

    [Fact]
    public void Hallazgo_11_tras_rearmar_la_simulacion_el_aplauso_vuelve_a_sonar()
    {
        using var live = new LiveSimulation(F6Catalog.Catalog);
        live.Set(MicCircuit());
        live.SetAudioSource("MK1", new ClapSource(0.05));
        double Swing()
        {
            double max = 0;
            for (int i = 0; i < 1000; i++)
            {
                var snap = live.Advance(0.0005);
                max = Math.Max(max, Math.Abs(snap.Voltage(new PinRef("MK1", "OUT")) ?? 0) - 0);
            }

            return max;
        }

        double rest = live.Advance(0.001).Voltage(new PinRef("MK1", "OUT")) ?? 0;
        double first = Swing() - rest;
        live.Reset();
        double rest2 = live.Advance(0.001).Voltage(new PinRef("MK1", "OUT")) ?? 0;
        double second = Swing() - rest2;
        Assert.True(first > 0.3, $"el primer aplauso no se oyó ({first:0.000} V)");
        Assert.True(second > 0.3, $"tras rearmar el aplauso no vuelve a sonar ({second:0.000} V)");
    }

    private sealed class ToneFirmware : FakeFirmware
    {
        public override void Start(FakeMicro mcu)
        {
            mcu.SetPin(PinState.Create(25, PinMode.PeripheralOutput));
            mcu.Pwm(new PwmDescriptor(25, 0, false, (ulong)(1e12 / 440), (ulong)(1e12 / 880), 0, 10, 1));
        }
    }

    [Fact]
    public void Hallazgo_12_el_pasivo_suena_al_maximo_aunque_su_definicion_tenga_corriente_maxima()
    {
        // El día que Buzzer_pasivo_9mm lleve maxCurrent, deja de ser «silencio» para IsBuzzer: no debe modularse por la corriente de continua.
        var passive = F4Catalog.Catalog.Get("Buzzer_pasivo_9mm");
        var catalog = F4Catalog.Catalog with { Components = [.. F4Catalog.Catalog.Components.Where(c => c.Id != passive.Id), passive with { Electrical = passive.Electrical with { MaxCurrent = 0.03 } }] };
        Assert.True(catalog.Get("Buzzer_pasivo_9mm").IsBuzzer);
        var sink = new MemoryAudioSink();
        using var live = new LiveSimulation(catalog) { Micros = new FakeHost().With("U1", () => new ToneFirmware()), Audio = new AudioEngine(sink) };
        var c = new Circ();
        c.Components.Add(new ComponentInstance("U1", "NodeMCU_32S"));
        c.Components.Add(new ComponentInstance("BZ1", "Buzzer_pasivo_9mm"));
        c.Connect(new("U1", "G25"), new("BZ1", "+"));
        c.Connect(new("BZ1", "-"), new("U1", "GND"));
        live.Set(c);
        for (int i = 0; i < 12; i++) live.Advance(0.05);
        live.Audio!.Flush();
        var samples = sink.ToArray();
        Assert.True(samples.Skip(samples.Length / 2).Max() > 0.45, "el pasivo suena por debajo de su volumen máximo");
    }
}
