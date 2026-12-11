// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Audio;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Editor;
using Unicomp.Core.Tests.Cosim;
using Unicomp.Core.Tests.Devices;
using Xunit.Abstractions;
using Circ = Unicomp.Core.Circuit.Circuit;

namespace Unicomp.Core.Tests.Audio;

/// <summary>El sonido de un zumbador del montaje de punta a punta con el micro falso: PWM del micro → modelo → motor de audio → sumidero.</summary>
public sealed class AudioLiveTests(ITestOutputHelper output)
{
    /// <summary>Lo que hace <c>tone(25, hertz)</c>: el LEDC saca un PWM al 50 % por G25 desde el arranque.</summary>
    private sealed class ToneFirmware(double hertz) : FakeFirmware
    {
        public override void Start(FakeMicro mcu)
        {
            mcu.SetPin(PinState.Create(25, PinMode.PeripheralOutput));
            ulong period = (ulong)(1e12 / hertz);
            mcu.Pwm(new PwmDescriptor(25, 0, false, period, period / 2, 0, 10, 1));
        }
    }

    private static Circ Montaje(string buzzer)
    {
        var c = new Circ();
        c.Components.Add(new ComponentInstance("U1", "NodeMCU_32S"));
        c.Components.Add(new ComponentInstance("BZ1", buzzer));
        c.Connect(new("U1", "G25"), new("BZ1", "+"));
        c.Connect(new("BZ1", "-"), new("U1", "GND"));
        return c;
    }

    private static float[] Run(string buzzer, double hertz, bool withAudio, out MemoryAudioSink sink)
    {
        sink = new MemoryAudioSink();
        using var live = new LiveSimulation(F4Catalog.Catalog) { Micros = new FakeHost().With("U1", () => new ToneFirmware(hertz)) };
        if (withAudio) live.Audio = new AudioEngine(sink);
        live.Set(Montaje(buzzer));
        for (int i = 0; i < 24; i++) live.Advance(0.05);
        live.Audio?.Flush();
        return sink.ToArray();
    }

    [Fact]
    public void El_tone_de_440_Hz_del_micro_suena_a_440_Hz_medidos_con_FFT_en_el_sumidero()
    {
        var samples = Run("Buzzer_pasivo_9mm", 440, true, out _);
        Assert.InRange(samples.Length, 1.1 * AudioFormat.SampleRate, 1.2 * AudioFormat.SampleRate);
        // El micro falso arranca con su propio retraso: se mide la segunda mitad, ya sonando.
        var tail = samples.AsSpan(samples.Length / 2).ToArray();
        double f = Fft.PeakFrequency(tail);
        output.WriteLine($"zumbador pasivo con tone(25, 440): {f:0.000} Hz en {samples.Length} muestras");
        Assert.Equal(440, f, 0.1);
    }

    [Fact]
    public void Sin_el_motor_de_audio_no_se_entrega_nada()
    {
        Run("Buzzer_pasivo_9mm", 440, false, out var sink);
        Assert.Equal(0, sink.Count);
    }

    [Fact]
    public void El_activo_con_el_pin_en_alto_suena_a_2300_Hz()
    {
        var sink = new MemoryAudioSink();
        var c = new Circ();
        c.Components.Add(new ComponentInstance("V1", "Fuente_12V_5A"));
        c.Components.Add(new ComponentInstance("PS1", "Buck_LM2596", 5));
        c.Components.Add(new ComponentInstance("BZ1", "Buzzer_12mm"));
        c.Connect(new("V1", "+V1"), new("PS1", "IN+"));
        c.Connect(new("V1", "-V1"), new("PS1", "IN-"));
        c.Connect(new("PS1", "OUT+"), new("BZ1", "+"));
        c.Connect(new("PS1", "OUT-"), new("BZ1", "-"));
        c.Connect(new("PS1", "OUT-"), new("V1", "-V1"));
        using var live = new LiveSimulation(F4Catalog.Catalog) { Audio = new AudioEngine(sink) };
        live.Set(c);
        for (int i = 0; i < 20; i++) live.Advance(0.05);
        live.Audio!.Flush();
        var samples = sink.ToArray();
        var tail = samples.AsSpan(samples.Length / 2).ToArray();
        double f = Fft.PeakFrequency(tail);
        output.WriteLine($"zumbador activo a 5 V: {f:0.000} Hz, pico {tail.Max():0.00}");
        Assert.Equal(2300, f, 0.2);
        Assert.True(tail.Max() > 0.3, "con 5 V debe sonar a todo volumen");
    }
}
