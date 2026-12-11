// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Unicomp.Core.Cosim;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests.Cosim;

/// <summary>F1.1: el coordinador con el micro falso en proceso, por el mismo protocolo de la región que hablará el módulo.</summary>
public class CosimCoordinatorTests(ITestOutputHelper output)
{
    private static PinState Out(int gpio, bool level) => PinState.Create(gpio, PinMode.GpioOutput, level, inputEnabled: true);

    [Fact]
    public void Un_flanco_llega_al_micro_con_su_sello_exacto()
    {
        var seen = new List<(ulong Now, int Gpio, bool Level)>();
        using var rig = new CosimRig(new LambdaFirmware(pin: (m, g, l) => seen.Add((m.Now, g, l))));
        ulong[] stamps = [123_457, 999_999, 1_000_000, 1_000_001, 2_345_678, 7_000_003];
        bool level = true;
        foreach (ulong s in stamps) { rig.Port.Edge(s, 27, level); level = !level; }
        rig.Run(0.01);
        Assert.Equal(stamps.Length, seen.Count);
        for (int i = 0; i < stamps.Length; i++)
        {
            Assert.Equal(27, seen[i].Gpio);
            // icount corta a la instrucción: el sello se cumple en [s, s + 2^shift).
            Assert.InRange(seen[i].Now - stamps[i], 0ul, 3ul);
        }
        Assert.Equal(new[] { true, false, true, false, true, false }, seen.Select(s => s.Level));
    }

    [Fact]
    public void Una_salida_entra_al_mundo_con_el_retraso_de_la_corrida()
    {
        using var rig = new CosimRig(new LambdaFirmware(start: m =>
        {
            m.At(250_000, x => x.SetPin(Out(2, true)));
            m.At(1_250_000, x => x.SetPin(Out(2, false)));
        }));
        rig.Run(0.005);
        var pins = rig.Port.Pins.Where(p => p.State.Gpio == 2).ToList();
        Assert.Equal(2, pins.Count);
        // L = T_w − T_m0 = 1 ms: el sello del micro más el cuanto.
        Assert.Equal(1_250_000ul, pins[0].T);
        Assert.Equal(2_250_000ul, pins[1].T);
        Assert.Equal(1_000_000ul, rig.Coordinator.LastQuantum.Ns);
    }

    /// <summary>
    /// Determinismo (§2.4.2): diez corridas con las mismas entradas dan la misma traza aunque el mundo se pida en tramos de tamaños
    /// distintos, como en la App, donde el tramo sale del reloj de pared: las corridas no dependen del tramo.
    /// </summary>
    [Fact]
    public void Diez_corridas_con_las_mismas_entradas_dan_la_misma_traza()
    {
        string first = "";
        for (int run = 0; run < 10; run++)
        {
            using var rig = new CosimRig(new EchoFirmware());
            for (int i = 0; i < 200; i++) rig.Port.Edge((ulong)(i * 137_911 + 5), 27, i % 2 == 0);
            rig.Port.Analog[4] = 1_234_567;
            var random = new Random(run);
            while (rig.World.NowNs < 50_000_000)
                rig.Coordinator.Advance(Math.Min(50_000_000, rig.World.NowNs + (run == 0 ? 50_000_000ul : (ulong)random.Next(1, 30) * 100_000)));
            Assert.Equal(50_000_000ul, rig.World.NowNs);
            var trace = new StringBuilder();
            foreach (var (t, s) in rig.Port.Pins) trace.Append(t).Append(':').Append(s.Raw).Append(';');
            foreach (var (t, text) in rig.Port.Uart) trace.Append(t).Append('=').Append(text);
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trace.ToString())));
            Assert.True(rig.Port.Pins.Count > 150);
            if (run == 0) first = hash;
            else Assert.Equal(first, hash);
        }
    }

    [Fact]
    public void M2W_lleno_corta_la_corrida_y_la_de_resto_no_pierde_nada()
    {
        // 30 000 cambios en el primer milisegundo: 480 kB, casi dos anillos de M2W.
        using var rig = new CosimRig(new LambdaFirmware(start: m =>
        {
            for (int i = 0; i < 30_000; i++)
            {
                int n = i;
                m.At((ulong)(10 + 30 * i), x => x.SetPin(Out(4, n % 2 == 0)));
            }
        }));
        rig.Run(0.004);
        Assert.True(rig.Coordinator.RestRuns >= 1, $"corridas de resto: {rig.Coordinator.RestRuns}");
        var pins = rig.Port.Pins.Where(p => p.State.Gpio == 4).ToList();
        Assert.Equal(30_000, pins.Count);
        for (int i = 0; i < pins.Count; i++) Assert.Equal(i % 2 == 0, pins[i].State.Level);
        for (int i = 1; i < pins.Count; i++) Assert.True(pins[i].T >= pins[i - 1].T);
        Assert.Empty(rig.Coordinator.Faults);
    }

    [Fact]
    public void Una_llamada_sincrona_se_atiende_en_el_acto_con_el_sello_del_micro()
    {
        uint got = 0;
        using var rig = new CosimRig(new LambdaFirmware(start: m => m.At(600_000, x => got = x.I2c(0, 0x38, 6))));
        rig.Port.Answer = (kind, a, _) => (0, kind == 1 && (a >> 8 & 0xFF) == 0x38 ? 0x5Au : 0xFFu);
        rig.Run(0.003);
        Assert.Equal(0x5Au, got);
        var call = Assert.Single(rig.Port.Calls);
        Assert.Equal(600_000ul, call.T);
        Assert.Equal(0x00063800u, call.A);
    }

    [Fact]
    public void Una_salida_hacia_un_lazo_rapido_pasa_a_modo_fino_y_vuelve()
    {
        var reactions = new List<ulong>();
        ulong sent = 0;
        using var rig = new CosimRig(new LambdaFirmware(
            start: m => m.At(3_000_000, x => { sent = x.Now; x.SetPin(Out(4, true)); }),
            pin: (m, g, l) => { if (g == 5) reactions.Add(m.Now - sent); }), processors: 16);
        rig.Port.Loop = (4, 5);
        rig.Port.Slack[4] = 8;
        rig.Run(0.0041);
        // La salida a 3 ms entra en el mundo a 4 ms (cuanto normal) y pasa a modo fino: 5 µs con espera activa.
        Assert.Equal(new CosimQuantum(5_000, true), rig.Coordinator.LastQuantum);
        rig.Run(0.0021);
        Assert.Equal(CosimQuanta.Normal, rig.Coordinator.LastQuantum);
        Assert.Single(reactions);
        Assert.Empty(rig.Coordinator.Warnings);
    }

    /// <summary>Sin núcleo libre el cuanto es el mismo (lo que ve el micro no depende del equipo); solo la barrera pasa a evento, y avisa.</summary>
    [Fact]
    public void Sin_nucleo_libre_el_modo_fino_espera_con_evento_y_avisa()
    {
        using var rig = new CosimRig(new LambdaFirmware(start: m => m.At(100_000, x => x.SetPin(Out(4, true)))), processors: 4);
        rig.Port.Slack[4] = 8;
        rig.Run(0.0012);
        Assert.Equal(5_000ul, rig.Coordinator.LastQuantum.Ns);
        Assert.False(rig.Coordinator.LastQuantum.Spin);
        Assert.Contains(rig.Coordinator.Warnings, w => w.Contains("8 µs", StringComparison.Ordinal) && w.Contains("núcleo libre", StringComparison.Ordinal));
    }

    [Fact]
    public void El_mismo_montaje_da_la_misma_traza_con_y_sin_nucleo_libre()
    {
        string Trace(int processors)
        {
            using var rig = new CosimRig(new LambdaFirmware(
                start: m => m.At(100_000, x => x.SetPin(Out(4, true))),
                pin: (m, g, l) => { if (g == 5) m.After(3_000, x => x.SetPin(Out(2, l))); }), processors: processors);
            rig.Port.Loop = (4, 5);
            rig.Port.Slack[4] = 8;
            rig.Run(0.004);
            return string.Join(";", rig.Port.Pins.Select(p => $"{p.T}:{p.State.Raw}"));
        }
        Assert.Equal(Trace(16), Trace(4));
    }

    [Fact]
    public void Matar_el_micro_lo_deja_en_rojo_y_el_mundo_sigue()
    {
        using var rig = new CosimRig(new LambdaFirmware(start: m => m.At(2_000_000, x => x.SetPin(Out(2, true)))));
        rig.Run(0.003);
        rig.Micro.Kill();
        rig.Run(0.01);
        var fault = Assert.Single(rig.Coordinator.Faults);
        Assert.Equal(McuFaultKind.Closed, fault.Kind);
        Assert.Equal("El micro U1 se cerró (código -1)", fault.Message);
        Assert.True(rig.Port.Detached);
        Assert.Equal(13_000_000ul, rig.World.NowNs);
    }

    [Fact]
    public void Un_micro_sin_latido_no_responde()
    {
        using var rig = new CosimRig(new LambdaFirmware(), hung: TimeSpan.FromMilliseconds(300));
        rig.Run(0.002);
        rig.Micro.Hang();
        var clock = Stopwatch.StartNew();
        rig.Run(0.002);
        var fault = Assert.Single(rig.Coordinator.Faults);
        Assert.Equal((McuFaultKind.Hung, "El micro U1 no responde"), (fault.Kind, fault.Message));
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.25, 5);
        Assert.True(rig.Micro.Exited.WaitOne(2000));
    }

    [Fact]
    public void Datos_invalidos_cierran_el_micro_y_un_tipo_desconocido_se_salta()
    {
        using (var rig = new CosimRig(new LambdaFirmware(start: m => m.At(10_000, x => x.EmitRaw(0x0299, 7)))))
        {
            rig.Run(0.003);
            Assert.Empty(rig.Coordinator.Faults);
            Assert.Contains(rig.Coordinator.Warnings, w => w.Contains("0x0299", StringComparison.Ordinal));
        }
        using (var rig = new CosimRig(new LambdaFirmware(start: m => m.At(10_000, x => x.EmitRaw((ushort)RecordKind.PinState, 0x8000_0000)))))
        {
            rig.Run(0.003);
            var fault = Assert.Single(rig.Coordinator.Faults);
            Assert.Equal((McuFaultKind.InvalidData, "El micro U1 mandó datos inválidos"), (fault.Kind, fault.Message));
            Assert.True(rig.Micro.Exited.WaitOne(2000));
        }
    }

    [Fact]
    public void La_pista_analogica_cubre_la_corrida_e_interpola_al_sello()
    {
        var reads = new List<double>();
        var world = new RampWorld();
        using var rig = new CosimRig(new LambdaFirmware(start: m =>
        {
            foreach (ulong t in new ulong[] { 150_000, 1_234_568, 2_999_996 }) m.At(t, x => reads.Add(x.ReadMillivolts(32)));
        }), world);
        world.Port = rig.Port;
        rig.Run(0.004);
        // La rampa del mundo sube 1 mV por µs en G32: el micro lee la tensión de su instante.
        Assert.Equal(3, reads.Count);
        Assert.Equal(150.0, reads[0], 3);
        Assert.Equal(1234.568, reads[1], 3);
        Assert.Equal(2999.996, reads[2], 3);
    }

    [Fact]
    public void La_corrida_1_lleva_el_nivel_inicial_de_cada_GPIO()
    {
        var levels = new List<bool>();
        using var rig = new CosimRig(new LambdaFirmware(start: m => levels.Add(m.DigitalRead(15))));
        rig.Port.SetInitial(15, true);
        rig.Run(0.002);
        Assert.Equal([true], levels);
        Assert.Empty(rig.Coordinator.Faults);
    }

    [Fact]
    public void Un_paso_del_MNA_que_no_divide_el_cuanto_deja_pasos_iguales()
    {
        var world = new ClockWorld(30_000) { Record = true };
        using var rig = new CosimRig(new LambdaFirmware(), world);
        rig.Run(0.0021);
        Assert.All(world.Steps.Take(world.Steps.Count - 1), s => Assert.Equal(30_000ul, s.To - s.From));
        Assert.Equal(2_100_000ul, world.NowNs);
    }

    [Fact]
    public void La_barra_dice_quien_limita()
    {
        var meter = new CosimSpeedMeter();
        meter.SetMicros([("U1", "ESP32")]);
        for (int i = 0; i < 20; i++)
            meter.Add(TimeSpan.FromMilliseconds(50), 7_500_000, TimeSpan.FromMilliseconds(5), [TimeSpan.FromMilliseconds(45)], [0]);
        var speed = meter.Read();
        Assert.Equal("×0,15", speed.Text);
        Assert.True(speed.Attention);
        Assert.Equal("Limita U1 (ESP32): su firmware no duerme. La emulación da ×0,15", speed.Advice);
        Assert.Equal("U1", speed.SleeplessMicro);
        // La tarjeta del micro (§2.4.5): 7,5 ms virtuales por 45 ms de su fase M = ×0,17 propio; sin ocio, CPU ocupada al 100 %.
        var (own, busy) = Assert.Single(meter.Micros());
        Assert.Equal(7.5 / 45, own, 6);
        Assert.Equal(1.0, busy, 6);
        meter.Clear();
        for (int i = 0; i < 20; i++)
            meter.Add(TimeSpan.FromMilliseconds(50), 30_000_000, TimeSpan.FromMilliseconds(45), [TimeSpan.FromMilliseconds(5)], [30_000_000]);
        Assert.Equal(("×0,6", false), (meter.Read().Text, meter.Read().Attention));
        meter.Clear();
        meter.Add(TimeSpan.FromMilliseconds(50), 50_000_000, TimeSpan.FromMilliseconds(1), [TimeSpan.FromMilliseconds(1)], [50_000_000]);
        Assert.Equal("Tiempo real", meter.Read().Text);
        Assert.Equal("6", CosimSpeedMeter.Format(6.04));
        Assert.Equal("1,5", CosimSpeedMeter.Format(1.46));
    }

    [Theory]
    [InlineData(60, true, 50_000, false)]
    [InlineData(25, true, 20_000, false)]
    [InlineData(15, true, 10_000, true)]
    [InlineData(8, true, 5_000, true)]
    [InlineData(3, true, 2_000, true)]
    [InlineData(8, false, 5_000, false)]
    public void Escalera_del_modo_fino(double slack, bool freeCore, ulong ns, bool spin)
    {
        var q = CosimQuanta.Fine(slack, freeCore);
        Assert.Equal((ns, spin), (q.Ns, q.Spin));
        Assert.Equal(!freeCore && slack < 20, q.Warning is not null);
        Assert.True(CosimQuanta.FreeCore(16, 2));
        Assert.False(CosimQuanta.FreeCore(4, 1));
    }

    /// <summary>
    /// Coste de la barrera en proceso con el micro falso (§2.4.4: cierra la escalera del modo fino). Mundo vacío, un micro que
    /// duerme, cuantos de 2 a 50 µs con espera activa y con evento. Las cifras van a experimentos.md §13.
    /// </summary>
    [Fact]
    public void Coste_de_la_barrera_en_proceso()
    {
        var rows = new List<string>();
        foreach (bool spin in new[] { true, false })
        {
            foreach (ulong us in new ulong[] { 2, 5, 10, 20, 50 })
            {
                using var rig = new CosimRig(new LambdaFirmware());
                rig.Coordinator.FixedQuantum = new CosimQuantum(us * 1000, spin);
                // «Evento»: los dos lados duermen enseguida, como cuando el otro tarda más que la espera breve.
                if (!spin) (rig.Engine.SpinLimit, rig.Micro.SpinLimit) = (0, 0);
                rig.Run(0.0011);
                var q = rig.Coordinator.LastQuantum;
                long runs = rig.Coordinator.Runs;
                var clock = Stopwatch.StartNew();
                rig.Run(0.0019);
                double perRun = clock.Elapsed.TotalMicroseconds / (rig.Coordinator.Runs - runs);
                rows.Add($"Q = {q.Ns / 1000.0,4:0} µs  {(q.Spin ? "activa" : "evento"),-6}  {perRun,7:0.0} µs por cuanto");
            }
        }
        foreach (string r in rows) output.WriteLine(r);
        Assert.Equal(10, rows.Count);
    }

    /// <summary>Devuelve cada flanco de G27 en G2 37 µs después e imprime una línea cada 5 ms.</summary>
    private sealed class EchoFirmware : FakeFirmware
    {
        private int _count;

        public override void Start(FakeMicro mcu) => Tick(mcu);

        private void Tick(FakeMicro mcu)
        {
            mcu.Print($"t={mcu.Now} n={_count} v={mcu.ReadMillivolts(32):0.000}\n");
            mcu.After(5_000_000, Tick);
        }

        public override void OnPinLevel(FakeMicro mcu, int gpio, bool level)
        {
            _count++;
            mcu.After(37_000, m => m.SetPin(PinState.Create(2, PinMode.GpioOutput, level)));
        }
    }

    /// <summary>Mundo con una rampa de 1 mV/µs en G32 (fila 4), para la interpolación de la pista.</summary>
    private sealed class RampWorld : ICosimWorld
    {
        public ScriptPort? Port { get; set; }

        public ulong NowNs { get; private set; }

        public ulong StepNs => 100_000;

        public void Advance(ulong dtNs)
        {
            NowNs += dtNs;
            if (Port is not null) Port.Analog[4] = (int)NowNs;
        }
    }
}
