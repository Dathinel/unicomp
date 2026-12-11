// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Audio;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Cosim;
using Unicomp.Core.Devices;
using Unicomp.Core.Devices.BuiltIn;
using Unicomp.Core.Tests.Devices;
using Circ = Unicomp.Core.Circuit.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Audio;

/// <summary>
/// F6, audio: lo que se entrega al <see cref="IAudioSink"/> (sin altavoz) medido con FFT, y el micrófono analógico que oye lo que
/// inyecta una <see cref="IAudioSource"/>.
/// </summary>
public sealed class AudioTests(ITestOutputHelper output)
{
    private static PwmDescriptor Pwm(double hertz, double duty = 0.5, int gpio = 25) =>
        new(gpio, 0, false, (ulong)(1e12 / hertz), (ulong)(1e12 / hertz * duty), 0, 10, 1);

    /// <summary>Un segundo de audio de un zumbador que empezó a sonar a la vez, medido en el sumidero.</summary>
    private static float[] Render(ISoundEmitter emitter, double seconds = 1)
    {
        var sink = new MemoryAudioSink();
        var engine = new AudioEngine(sink);
        // Pasos de 100 µs, como el MNA.
        for (double t = 1e-4; t <= seconds + 1e-9; t += 1e-4) engine.Advance(t, [emitter]);
        engine.Flush();
        return sink.ToArray();
    }

    [Fact]
    public void La_FFT_mide_una_senoidal_al_centesimo_de_hercio()
    {
        var samples = new float[AudioFormat.SampleRate];
        new SignalSource(AudioWave.Sine, 1234.5, 94).Read(samples);
        double f = Fft.PeakFrequency(samples);
        output.WriteLine($"senoidal de 1234,5 Hz medida: {f:0.000} Hz");
        Assert.Equal(1234.5, f, 0.05);
    }

    [Fact]
    public void Un_zumbador_pasivo_con_PWM_de_440_Hz_suena_a_440_Hz_medidos_con_FFT()
    {
        var buzzer = new Buzzer(false);
        buzzer.Attach(new TestDeviceHost());
        buzzer.OnPwm("+", Pwm(440));
        var samples = Render(buzzer);
        Assert.Equal(AudioFormat.SampleRate, samples.Length);
        double f = Fft.PeakFrequency(samples);
        output.WriteLine($"pasivo: {f:0.000} Hz (pico {samples.Max():0.00})");
        Assert.Equal(440, f, 0.05);
        Assert.InRange(samples.Max(), 0.3, 0.6);
    }

    [Fact]
    public void El_zumbador_activo_suena_a_2300_Hz_y_se_calla_sin_alimentacion()
    {
        var buzzer = new Buzzer(true);
        buzzer.Attach(new TestDeviceHost());
        buzzer.OnPin(new PinEvent("+", true, 0));
        double f = Fft.PeakFrequency(Render(buzzer));
        output.WriteLine($"activo: {f:0.000} Hz");
        Assert.Equal(2300, f, 0.05);
        buzzer.OnPin(new PinEvent("+", false, 1));
        Assert.All(Render(buzzer), s => Assert.Equal(0f, s));
    }

    [Fact]
    public void La_cuadrada_no_pliega_armonicos_en_la_banda_audible()
    {
        // Una cuadrada ingenua de 6,1 kHz pliega su 5.º armónico (30,5 kHz) a 17,5 kHz, a −14 dB del fundamental; con PolyBLEP de 2 muestras queda cerca de −28 dB.
        var buzzer = new Buzzer(false);
        buzzer.Attach(new TestDeviceHost());
        buzzer.OnPwm("+", Pwm(6100));
        var samples = Render(buzzer, 0.5);
        var spectrum = new System.Numerics.Complex[16384];
        for (int i = 0; i < spectrum.Length; i++) spectrum[i] = samples[i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (spectrum.Length - 1)));
        Fft.Transform(spectrum);
        double binHz = (double)AudioFormat.SampleRate / spectrum.Length;
        double fundamental = spectrum.Skip((int)(6000 / binHz)).Take((int)(200 / binHz)).Max(c => c.Magnitude);
        double alias = spectrum.Skip((int)(17300 / binHz)).Take((int)(400 / binHz)).Max(c => c.Magnitude);
        output.WriteLine($"fundamental {fundamental:0.0}, alias a 17,5 kHz {alias:0.0} ({20 * Math.Log10(alias / fundamental):0.0} dB)");
        Assert.True(alias < fundamental * 0.06, "el armónico plegado se oye");
    }

    [Fact]
    public void El_WAV_se_escribe_y_se_lee_con_su_forma()
    {
        var tone = new float[4800];
        for (int i = 0; i < tone.Length; i++) tone[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * i / AudioFormat.SampleRate));
        var back = WavFile.Read(WavFile.Write(tone));
        Assert.Equal(tone.Length, back.Length);
        Assert.Equal(1000, Fft.PeakFrequency(back), 0.5);
        Assert.Equal(0.5, back.Max(), 0.001);
    }

    private static ComponentCatalog MicCatalog()
    {
        var down = new Vector3(0, -1, 0);
        var source = new ComponentDefinition("fuente_dc", "Fuente DC", "fuentes", "V",
            [new("+", PinKind.Terminal, new(0, 0.01f, 0.005f), down, Role: PinRole.PowerOut, NominalVoltage: 3.3), new("-", PinKind.Terminal, new(0, 0.01f, -0.005f), down, Role: PinRole.Ground)],
            new(ElectricalModel.Supply, 3.3), new(SymbolKind.Source));
        var mic = new ComponentDefinition("mic", "Micrófono", "sensores", "MK",
            [new("VCC", PinKind.Male, new(0, 0, 0), down, Role: PinRole.PowerIn), new("OUT", PinKind.Male, new(0.00254f, 0, 0), down, Role: PinRole.Output), new("GND", PinKind.Male, new(0.00508f, 0, 0), down, Role: PinRole.Ground)],
            new(ElectricalModel.Module, 0, 5.5, 0.01, Behavior: "microphone") { Sensor = new SensorSpec("sound", [new SensorQuantity("Sonido", "dB SPL", 0, 130, 0)]) },
            new(SymbolKind.Module));
        return new ComponentCatalog(1, [source, mic]);
    }

    /// <summary>La salida del micrófono (V) cada 100 µs durante <paramref name="seconds"/>, con el sonido dado.</summary>
    private static double[] MicOutput(IAudioSource? source, double seconds, double? stimulus = null)
    {
        var catalog = MicCatalog();
        var circuit = new Circ();
        circuit.Components.Add(new ComponentInstance("V1", "fuente_dc"));
        circuit.Components.Add(new ComponentInstance("MK1", "mic", Stimulus: stimulus));
        circuit.Connect(new("V1", "+"), new("MK1", "VCC"));
        circuit.Connect(new("V1", "-"), new("MK1", "GND"));
        var sim = CircuitAnalysis.Simulation(circuit, catalog);
        if (source is not null) ((IAudioInput)sim.Elements["MK1"]).Source = source;
        int node = sim.Nodes.Node(new("MK1", "OUT"));
        var volts = new double[(int)Math.Round(seconds / 1e-4)];
        for (int i = 0; i < volts.Length; i++)
        {
            sim.Simulator.Step(1e-4);
            volts[i] = sim.Simulator.Voltage(node);
        }

        return volts;
    }

    [Fact]
    public void El_microfono_sin_sonido_esta_polarizado_a_VCC_entre_2()
    {
        var volts = MicOutput(null, 0.05);
        Assert.All(volts.Skip(5), v => Assert.Equal(1.65, v, 0.01));
    }

    [Fact]
    public void El_microfono_da_su_sensibilidad_por_la_ganancia_sobre_VCC_entre_2()
    {
        // 94 dB SPL = 1 Pa eficaz: 1,414 Pa de pico × 6,3 mV/Pa × 25 = 0,223 V de pico sobre 1,65 V; a 1 kHz y 10 kHz de muestreo, con el filtro de caja de un paso.
        var volts = MicOutput(new SignalSource(AudioWave.Sine, 1000, 94), 0.4);
        var tail = volts.Skip(400).ToArray();
        double mean = tail.Average(), peak = tail.Max() - mean;
        double f = Fft.PeakFrequency(tail.Select(v => (float)(v - mean)).ToArray(), 10_000);
        output.WriteLine($"micrófono a 94 dB: media {mean:0.000} V, pico {peak:0.000} V, {f:0.0} Hz");
        Assert.Equal(1.65, mean, 0.01);
        // El filtro de caja de 100 µs a 1 kHz atenúa sinc(0,1) = 0,984.
        Assert.Equal(0.2227 * 0.984, peak, 0.01);
        Assert.Equal(1000, f, 3);
    }

    [Fact]
    public void Un_aplauso_inyectado_por_la_fuente_pasa_de_los_500_mV_y_el_silencio_no()
    {
        var quiet = MicOutput(new SignalSource(AudioWave.WhiteNoise, 0, 40), 0.3);
        var clap = MicOutput(new ClapSource(0.1), 0.3);
        double Swing(double[] v) => v.Skip(5).Max(x => Math.Abs(x - 1.65));
        output.WriteLine($"ruido de 40 dB: {Swing(quiet) * 1000:0} mV; aplauso: {Swing(clap) * 1000:0} mV");
        Assert.True(Swing(quiet) < 0.05);
        Assert.True(Swing(clap) > 0.5);
        // Antes del aplauso, nada.
        Assert.All(clap.Take(990).Skip(5), v => Assert.Equal(1.65, v, 0.005));
    }

    [Fact]
    public void Sin_fuente_el_microfono_oye_un_tono_de_1_kHz_con_el_nivel_de_su_estimulo()
    {
        var volts = MicOutput(null, 0.4, stimulus: 94);
        var tail = volts.Skip(400).ToArray();
        Assert.Equal(0.2227 * 0.984, tail.Max() - tail.Average(), 0.01);
        Assert.Equal(1000, Fft.PeakFrequency(tail.Select(v => (float)(v - tail.Average())).ToArray(), 10_000), 3);
    }

    [Fact]
    public void La_salida_se_recorta_a_un_margen_de_cada_riel()
    {
        // 130 dB SPL (63 Pa eficaces) satura el amplificador de 3,3 V.
        var volts = MicOutput(new SignalSource(AudioWave.Sine, 200, 130), 0.1);
        Assert.InRange(volts.Skip(5).Max(), 3.0, 3.2);
        Assert.InRange(volts.Skip(5).Min(), 0.05, 0.3);
    }
}
