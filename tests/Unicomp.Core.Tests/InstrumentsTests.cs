// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Simulation;
using Unicomp.Core.Tests.Ngspice;

namespace Unicomp.Core.Tests;

/// <summary>Instrumentos de banco: las medidas, el disparo y los cursores del osciloscopio, sus cuatro canales, y el multímetro por modos.</summary>
public class InstrumentsTests
{
    private const double Dt = 1e-4;

    private static double[] Square(double hz, double duty, double low, double high, int samples) =>
        [.. Enumerable.Range(0, samples).Select(i => (i * Dt * hz) % 1 < duty ? high : low)];

    // ---------- Osciloscopio ----------

    [Fact]
    public void Medidas_de_una_cuadrada_frecuencia_periodo_anchos_ciclo_de_trabajo_y_niveles()
    {
        // 100 Hz, 25 % en alto, de 0 a 3,3 V; arranca a media baja para que haya flancos de los dos tipos enteros.
        var m = ScopeTrace.Measure(Square(100, 0.25, 0, 3.3, 2000)[50..], Dt)!;
        Assert.Equal(100, m.FrequencyHz!.Value, 3);
        Assert.Equal(0.010, m.PeriodSeconds!.Value, 6);
        Assert.Equal(0.0025, m.HighSeconds!.Value, 6);
        Assert.Equal(0.0075, m.LowSeconds!.Value, 6);
        Assert.Equal(0.25, m.Duty!.Value, 4);
        Assert.Equal(3.3, m.Vpp, 9);
        Assert.Equal(3.3, m.Vmax, 9);
        Assert.Equal(0, m.Vmin, 9);
        Assert.Equal(3.3 * 0.25, m.Vmean, 6);
        Assert.Equal(3.3 * 0.5, m.Vrms, 6);
    }

    [Fact]
    public void Medidas_de_un_seno_con_offset_media_eficaz_y_eficaz_de_alterna()
    {
        // 2 V de pico sobre 1 V a 50 Hz en una ventana que no es un número entero de ciclos (0,2137 s).
        double[] samples = [.. Enumerable.Range(0, 2137).Select(i => 1 + 2 * Math.Sin(2 * Math.PI * 50 * i * Dt + 0.7))];
        var m = ScopeTrace.Measure(samples, Dt)!;
        Assert.Equal(50, m.FrequencyHz!.Value, 2);
        Assert.Equal(4, m.Vpp, 3);
        Assert.Equal(1, m.Vmean, 3);
        Assert.Equal(Math.Sqrt(1 + 2), m.Vrms, 3);
        Assert.Equal(Math.Sqrt(2), m.VrmsAc, 3);
        Assert.Equal(0.5, m.Duty!.Value, 2);
    }

    [Fact]
    public void Un_pico_no_deja_la_frecuencia_en_nada_ni_cuenta_como_pulso()
    {
        // El caso del 393 discreto a 10 µs: DO llega a 8,29 V un paso en un flanco de una señal de 0,07 a 3,28 V.
        var samples = Square(113.7, 0.082, 0.07, 3.28, 400);
        var clean = ScopeTrace.Measure(samples, Dt)!;
        int edge = Array.FindIndex(samples, 50, v => v > 3);
        samples[edge] = 8.29;
        // Y un pico suelto de una muestra en mitad de un tramo bajo.
        samples[edge + 40] = 6;
        var m = ScopeTrace.Measure(samples, Dt)!;
        Assert.Equal(clean.FrequencyHz!.Value, m.FrequencyHz!.Value, 6);
        Assert.Equal(clean.HighSeconds!.Value, m.HighSeconds!.Value, 9);
        Assert.Equal(113.7, m.FrequencyHz.Value, 113.7 * 0.005);
        Assert.Equal(8.29, m.Vmax);
        Assert.Equal(113.7, ScopeTrace.FrequencyHz(samples, Dt)!.Value, 113.7 * 0.005);
    }

    [Fact]
    public void Un_pulso_de_una_sola_muestra_dentro_de_los_niveles_si_cuenta()
    {
        // 1 kHz con el paso de fábrica son 10 muestras por periodo: al 10 % hay una sola en alto y al 90 % una sola en bajo.
        double[] narrow = [.. Enumerable.Range(0, 2000).Select(i => i % 10 == 3 ? 5.0 : 0)], wide = [.. narrow.Select(v => 5 - v)];
        Assert.Equal(1000, ScopeTrace.Measure(narrow, Dt)!.FrequencyHz!.Value, 1.0);
        Assert.Equal(1000, ScopeTrace.Measure(wide, Dt)!.FrequencyHz!.Value, 1.0);
        Assert.Equal(1e-4, ScopeTrace.Measure(narrow, Dt)!.HighSeconds!.Value, 1e-5);
        // Un seno de 3 kHz (3,3 muestras por ciclo) tiene semiciclos de una muestra: no puede leerse como 1 kHz.
        double[] sine = [.. Enumerable.Range(0, 2000).Select(i => Math.Sin(2 * Math.PI * 3000 * i * Dt))];
        Assert.Equal(3000, ScopeTrace.FrequencyHz(sine, Dt)!.Value, 5.0);
    }

    [Fact]
    public void Una_senal_plana_o_sin_ciclo_completo_no_tiene_medidas_de_tiempo_pero_si_niveles()
    {
        var flat = ScopeTrace.Measure([.. Enumerable.Repeat(2.5, 100)], Dt)!;
        Assert.Null(flat.FrequencyHz);
        Assert.Null(flat.Duty);
        Assert.Equal(2.5, flat.Vmean, 9);
        Assert.Equal(2.5, flat.Vrms, 9);
        // Un solo escalón: un flanco, ningún periodo.
        var step = ScopeTrace.Measure([.. Enumerable.Range(0, 100).Select(i => i < 50 ? 0.0 : 5)], Dt)!;
        Assert.Null(step.FrequencyHz);
        Assert.Null(step.HighSeconds);
        Assert.Null(ScopeTrace.Measure([], Dt));
    }

    [Fact]
    public void El_disparo_encuentra_el_ultimo_flanco_que_deja_la_ventana_entera()
    {
        // Seno de 100 Hz: sube por 0 en las muestras 0, 100, 200…; baja por 0 en 50, 150…
        double[] samples = [.. Enumerable.Range(0, 1000).Select(i => Math.Sin(2 * Math.PI * 100 * (i - 0.5) * Dt))];
        Assert.Equal(701, ScopeTrace.Trigger(samples, ScopeEdge.Rising, 0, 250));
        Assert.Equal(751, ScopeTrace.Trigger(samples, ScopeEdge.Falling, 0, 200));
        // Con nivel: el cruce ascendente de 0,5 llega 30° después del de 0 (8,33 muestras).
        Assert.Equal(709, ScopeTrace.Trigger(samples, ScopeEdge.Rising, 0.5, 250));
        Assert.Null(ScopeTrace.Trigger(samples, ScopeEdge.Rising, 2, 250));
        // Canal elegible sobre el búfer.
        var buffer = new ScopeBuffer(2, 1000);
        foreach (double v in samples) buffer.Push([0, v]);
        Assert.Null(ScopeTrace.Trigger(buffer, new ScopeTrigger(0, ScopeEdge.Rising, 0.5), 250));
        Assert.Equal(709, ScopeTrace.Trigger(buffer, new ScopeTrigger(1, ScopeEdge.Rising, 0.5), 250));
    }

    [Fact]
    public void Los_cursores_dan_sus_diferencias_y_la_lectura_de_la_traza_en_su_instante()
    {
        var cursors = new ScopeCursors(T1: 0.002, T2: 0.012, V1: 0.5, V2: 3.3);
        Assert.Equal(0.010, cursors.DeltaT, 9);
        Assert.Equal(100, cursors.FrequencyHz!.Value, 6);
        Assert.Equal(2.8, cursors.DeltaV, 9);
        Assert.Null(new ScopeCursors(1, 1, 0, 0).FrequencyHz);
        double[] ramp = [0, 1, 2, 3];
        Assert.Equal(1.5, ScopeTrace.ValueAt(ramp, Dt, 1.5 * Dt)!.Value, 9);
        Assert.Equal(3, ScopeTrace.ValueAt(ramp, Dt, 3 * Dt)!.Value, 9);
        Assert.Null(ScopeTrace.ValueAt(ramp, Dt, 3.1 * Dt));
        Assert.Null(ScopeTrace.ValueAt(ramp, Dt, -Dt));
    }

    /// <summary>La estación con la onda del 49E en la fuente HALL (generador de archivo): reposa 50 ms y luego pasan los cuatro imanes.</summary>
    internal static Circuit.Circuit EstacionConOnda(string archivo)
    {
        var c = EstacionMeteoTests.Estacion();
        int hall = c.Components.FindIndex(x => x.Reference == "HALL");
        c.Components[hall] = c.Components[hall] with
        {
            Signal = SignalSpec.FromFile(Path.Combine(AppContext.BaseDirectory, "Datos", "estacion", archivo)) with { Delay = 0.05 },
        };
        return c;
    }

    [Theory]
    [InlineData("hall_150kmh.txt", 113.7, 0.72, 0.0352)]
    [InlineData("hall_20kmh.txt", 15.16, 5.41, 0.2639)]
    public void Con_la_onda_del_Hall_el_canal_2_en_DO_mide_la_frecuencia_y_el_ancho_del_pulso(string archivo, double hz, double anchoMs, double dura)
    {
        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(EstacionConOnda(archivo));
        // Cuatro canales: AO, DO, el cursor del trimmer y la salida del 49E.
        live.SetScopeNodes(live.Node(new("U3", "G34")), live.Node(new("U3", "G27")), live.Node(new("RV1", "2")), live.Node(new("HALL", "VCC")));
        live.Advance(0.05 + dura);
        var m = ScopeTrace.Measure(live.Scope, 1, live.Step)!;
        Assert.Equal(hz, m.FrequencyHz!.Value, hz * 0.005);
        Assert.Equal(anchoMs, m.HighSeconds!.Value * 1000, live.Step * 1000);
        Assert.Equal(anchoMs * hz / 1000, m.Duty!.Value, 0.012);
        Assert.Equal(3.284, m.Vmax, 0.002);
        Assert.InRange(m.Vmin, 0.065, 0.080);
        // AO (canal 1) baja con cada imán a la misma frecuencia; el canal 4 es la onda del archivo tal cual.
        Assert.Equal(hz, ScopeTrace.Measure(live.Scope, 0, live.Step)!.FrequencyHz!.Value, hz * 0.01);
        Assert.InRange(ScopeTrace.Measure(live.Scope, 3, live.Step)!.Vmax, 1.65, 1.67);

        // CSV con todas las columnas.
        Assert.Equal([0, 1, 2, 3], live.ActiveScopeChannels);
        string[] lines = live.ScopeCsv().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal("t (s);Canal 1 (V);Canal 2 (V);Canal 3 (V);Canal 4 (V)", lines[0]);
        Assert.Equal(live.Scope.Count + 1, lines.Length);
        Assert.Equal(5, lines[^1].Split(';').Length);
    }

    [Fact]
    public void Con_dos_sondas_el_CSV_sigue_siendo_de_tres_columnas_y_solo_salen_los_canales_con_sonda()
    {
        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(EstacionMeteoTests.Estacion());
        live.SetScopeNodes(live.Node(new("U3", "G34")), null, null, live.Node(new("U3", "G35")));
        live.Advance(0.001);
        Assert.Equal([0, 3], live.ActiveScopeChannels);
        string[] lines = live.ScopeCsv().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal("t (s);Canal 1 (V);Canal 4 (V)", lines[0]);
        Assert.StartsWith("0.0009;1.865", lines[^1], StringComparison.Ordinal);
        // El divisor de 10k + 10k a 3V3, con la fuga de 10 GΩ de la entrada del ESP32.
        Assert.Equal(1.65, double.Parse(lines[^1].Split(';')[2], CultureInfo.InvariantCulture), 5);
        Assert.Equal("t (s);Canal 1 (V);Canal 2 (V)", ScopeTrace.Csv(live.Scope, live.Step).Split('\n')[0].Trim());
    }

    [Fact]
    public void El_CSV_fotografia_todos_los_canales_a_la_vez_aunque_el_hilo_siga_grabando()
    {
        // Búfer lleno y un hilo empujando sin parar la misma cifra en los cuatro canales: cada fila debe traer cuatro columnas iguales.
        var buffer = new ScopeBuffer(4, 200);
        for (int i = 0; i < 200; i++) buffer.Push([i, i, i, i]);
        using var stop = new CancellationTokenSource();
        var writer = new Thread(() => { for (double v = 200; !stop.IsCancellationRequested; v++) buffer.Push([v, v, v, v]); });
        writer.Start();
        try
        {
            for (int k = 0; k < 300; k++)
                foreach (string line in ScopeTrace.Csv(buffer, Dt, [0, 1, 2, 3]).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1))
                {
                    string[] cols = line.Split(';');
                    Assert.True(cols[1] == cols[2] && cols[1] == cols[3] && cols[1] == cols[4], line);
                }
        }
        finally
        {
            stop.Cancel();
            writer.Join();
        }
    }

    // ---------- Multímetro ----------

    [Theory]
    [InlineData(4.98, "V", "4,980 V")]
    [InlineData(0.0102, "A", "10,20 mA")]
    [InlineData(999.9, "Ω", "999,9 Ω")]
    [InlineData(999.96, "Ω", "1,000 kΩ")]
    [InlineData(4700, "Ω", "4,700 kΩ")]
    [InlineData(1e6, "Ω", "1,000 MΩ")]
    [InlineData(113.7, "Hz", "113,7 Hz")]
    [InlineData(0, "V", "0,000 V")]
    [InlineData(-0.0000253, "A", "-25,30 µA")]
    [InlineData(4.5e-8, "A", "45,00 nA")]
    [InlineData(-1e-14, "V", "0,000 V")]
    [InlineData(4e-10, "A", "0,000 A")]
    [InlineData(1e-305, "A", "0,000 A")]
    [InlineData(double.PositiveInfinity, "Ω", "OL")]
    public void La_pantalla_del_multimetro_lleva_cuatro_digitos_y_prefijo(double value, string unit, string text)
    {
        Assert.Equal(text, MeterReading.Format(value, unit));
    }

    [Fact]
    public void Voltios_en_continua_y_en_alterna_y_frecuencia_sobre_la_ventana()
    {
        // Seno de 2 V de pico sobre 1 V a 50 Hz en una resistencia.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k"], "V1.VCC R1.1", "R1.2 V1.GND");
        c.Components[0] = c.Components[0] with { Signal = new SignalSpec(SignalShape.Sine, 2, 1, 50) };
        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(c);
        int a = live.Node(new("R1", "1"))!.Value, b = live.Node(new("R1", "2"))!.Value;
        live.Advance(0.003);
        // Sin ventana todavía: la tensión del instante (1 + 2·sen(54°)) y nada en alterna.
        Assert.Equal(1 + 2 * Math.Sin(2 * Math.PI * 50 * 0.003), live.Read(MeterFunction.VoltsDc, a, b).Value!.Value, 6);
        Assert.Equal(MeterReading.NoReading, live.Read(MeterFunction.VoltsAc, a, b).Text);
        live.Advance(0.2);
        Assert.Equal("1,000 V", live.Read(MeterFunction.VoltsDc, a, b).Text);
        Assert.Equal("1,414 V", live.Read(MeterFunction.VoltsAc, a, b).Text);
        Assert.Equal("50,00 Hz", live.Read(MeterFunction.Frequency, a, b).Text);
        // Con las puntas al revés la continua cambia de signo y la ventana empieza de nuevo.
        Assert.True(live.Read(MeterFunction.VoltsDc, b, a).Value < 0);
        Assert.Equal(0, live.Meter.Count);
    }

    [Theory]
    [InlineData(4.98, 2000)]
    [InlineData(1.865, 2000)]
    [InlineData(3.3, 500)]
    public void Voltios_en_alterna_sobre_una_continua_marcan_cero_y_no_el_residuo_del_redondeo(double volts, int samples)
    {
        var m = ScopeTrace.Measure([.. Enumerable.Repeat(volts, samples)], Dt)!;
        Assert.Equal(0, m.VrmsAc, 12);
        Assert.Equal("0,000 V", MeterReading.Format(m.VrmsAc, "V"));
    }

    [Fact]
    public void Ohmios_corriendo_sobre_un_tramo_que_cuelga_de_una_fuente_piden_desconectar_aunque_en_ese_instante_valga_cero()
    {
        // Pulso de 0 a 5 V que aún no ha llegado: R1 está a 0 V y sin corriente, pero colgada de la fuente. R2 está suelta.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_4k7"], "V1.VCC R1.1", "R1.2 V1.GND");
        c.Components[0] = c.Components[0] with { Signal = new SignalSpec(SignalShape.Pulse, 5, 0, 1, Delay: 1000) };
        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(c);
        int N(string component, string pin) => live.Node(new(component, pin))!.Value;
        live.Run();
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((live.Snapshot?.Time ?? 0) < 0.01 && DateTime.UtcNow < deadline) Thread.Sleep(5);
            Assert.Equal(0, live.Snapshot!.Voltage(N("R1", "1")), 9);
            Assert.Equal(LiveSimulation.DisconnectPower, live.Read(MeterFunction.Ohms, N("R1", "1"), N("R1", "2")).Text);
            Assert.Equal("4,700 kΩ", live.Read(MeterFunction.Ohms, N("R2", "1"), N("R2", "2")).Text);
        }
        finally { live.Pause(); }
        Assert.Equal("1,000 kΩ", live.Read(MeterFunction.Ohms, N("R1", "1"), N("R1", "2")).Text);
    }

    [Fact]
    public void La_continuidad_contra_la_salida_baja_de_un_puente_H_en_pausa_no_depende_del_orden_de_las_puntas()
    {
        // L298N con ENA en alto e IN1 en bajo: OUT1 queda saturada a masa. Apagado, esa etapa es su resistencia (0,5 Ω), no una fuente de 1,2 V.
        var catalog = StudentTestSupport.ExportedCatalog();
        var c = SpiceExportTests.Montar(["V1 Fuente_12V_5A", "U1 L298N", "R1 Resistencia_330"],
            "V1.+V1 U1.12V", "V1.-V1 U1.GND", "U1.5V U1.ENA", "U1.IN1 V1.-V1", "U1.IN2 V1.-V1", "U1.OUT1 R1.1", "R1.2 V1.+V1");
        using var live = new LiveSimulation(catalog);
        live.Set(c);
        live.Advance(0.05);
        int gnd = live.Node(new("U1", "GND"))!.Value, o = live.Node(new("U1", "OUT1"))!.Value;
        Assert.True(live.Snapshot!.Voltage(o) is > 1 and < 2);
        foreach (var reading in new[] { live.Read(MeterFunction.Continuity, gnd, o), live.Read(MeterFunction.Continuity, o, gnd) })
        {
            Assert.Equal("500,0 mΩ", reading.Text);
            Assert.True(reading.Beep);
        }
        // Medir no cambia lo que la simulación calcula después.
        Assert.Equal(live.Snapshot.Voltage(o), live.Advance(0.01).Voltage(o), 9);
    }

    [Fact]
    public void Amperios_en_serie_con_cualquier_pin_o_cable()
    {
        var c = EstacionMeteoTests.Estacion();
        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(c);
        live.Advance(0.06);
        // El colector de Q5 traga el LED y el pull-up: no es una pieza de dos patas y antes no se podía medir.
        Assert.Equal("1,885 mA", live.ReadAmps(new PinRef("Q5", "C")).Text);
        Assert.Equal("181,9 µA", live.ReadAmps(new PinRef("NTC1", "1")).Text);
        string wire = c.Wires.Single(w => w.A == new PinRef("U3", "3V3") && w.B == new PinRef("NTC1", "1")).Id;
        Assert.Equal("181,9 µA", live.ReadAmps(wire).Text);
        Assert.Equal(MeterReading.NoReading, live.ReadAmps("no-existe").Text);
        // Entre dos nodos sigue valiendo la pieza de dos patas que abrazan las puntas.
        Assert.Equal("181,9 µA", live.Read(MeterFunction.Amps, live.Node(new("NTC1", "1"))!.Value, live.Node(new("NTC1", "2"))!.Value).Text);
    }

    [Fact]
    public void Ohmios_con_la_simulacion_corriendo_solo_donde_no_hay_tension_y_continuidad_con_pitido()
    {
        // R1 alimentada; R2 y el interruptor S1 sueltos, sin alimentación.
        var c = SpiceExportTests.Montar(["V1 Bateria_9V_clip 5", "R1 Resistencia_1k", "R2 Resistencia_4k7", "S1 interruptor"], "V1.VCC R1.1", "R1.2 V1.GND", "R2.2 S1.1");
        c.Components[3] = c.Components[3] with { Closed = true };
        using var live = new LiveSimulation(SpiceExportTests.Catalog);
        live.Set(c);
        int N(string component, string pin) => live.Node(new(component, pin))!.Value;
        live.Run();
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((live.Snapshot?.Time ?? 0) < 0.01 && DateTime.UtcNow < deadline) Thread.Sleep(5);
            var powered = live.Read(MeterFunction.Ohms, N("R1", "1"), N("R1", "2"));
            Assert.Null(powered.Value);
            Assert.Equal("desconecta la alimentación", powered.Text);
            Assert.Equal("desconecta la alimentación", live.Read(MeterFunction.Continuity, N("R1", "1"), N("R1", "2")).Text);
            Assert.Equal("4,700 kΩ", live.Read(MeterFunction.Ohms, N("R2", "1"), N("R2", "2")).Text);
            var closed = live.Read(MeterFunction.Continuity, N("S1", "1"), N("S1", "2"));
            Assert.True(closed.Beep);
            Assert.Equal("1,000 mΩ", closed.Text);
            // Abrir el interruptor en caliente: deja de pitar y marca abierto.
            live.SetClosed("S1", false);
            var open = live.Read(MeterFunction.Continuity, N("S1", "1"), N("S1", "2"));
            Assert.False(open.Beep);
            Assert.Equal("OL", open.Text);
            Assert.False(live.Read(MeterFunction.Continuity, N("R2", "1"), N("R2", "2")).Beep);
        }
        finally { live.Pause(); }
        // En pausa mide también la resistencia alimentada, con las fuentes apagadas.
        Assert.Equal("1,000 kΩ", live.Read(MeterFunction.Ohms, N("R1", "1"), N("R1", "2")).Text);
    }
}
