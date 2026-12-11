// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.


using Unicomp.App.Views.Bench.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Simulation;

namespace Unicomp.App.Tests.Views;

/// <summary>Osciloscopio, ADC del micro y generador del banco: la tabla de medidas, los cursores, el disparo y los textos.</summary>
public sealed class InstrumentLogicTests
{
    private const double Dt = 1e-4;

    /// <summary>DO del KY-024 a 150 km/h: 113,7 Hz, 0,72 ms en alto a 3,284 V y el resto a 0,076 V.</summary>
    private static double[] Do(double seconds)
    {
        double period = 1 / 113.7;
        return [.. Enumerable.Range(0, (int)(seconds / Dt)).Select(i => (i * Dt % period) < 0.72e-3 ? 3.284 : 0.076)];
    }

    [Fact]
    public void La_tabla_de_medidas_del_DO_da_su_frecuencia_y_su_ancho()
    {
        var column = ScopePanel.Column(ScopePanel.Measure(Do(2), Dt));
        Assert.Equal(ScopePanel.Rows.Count, column.Count);
        var row = ScopePanel.Rows.Zip(column).ToDictionary(x => x.First, x => x.Second);
        Assert.StartsWith("113,", row["Frecuencia"]);
        Assert.EndsWith(" Hz", row["Frecuencia"]);
        Assert.EndsWith(" ms", row["Periodo"]);
        // Con paso de 0,1 ms el ancho de 0,72 ms se resuelve a un paso.
        Assert.Matches(@"^(6\d\d|7\d\d|8[0-2]\d),\d µs$", row["Ancho alto"]);
        Assert.Equal("3,208 V", row["Vpp"]);
        Assert.Equal("76,00 mV", row["Vmín"]);
        Assert.Equal("3,284 V", row["Vmáx"]);
        Assert.EndsWith(" %", row["Ciclo"]);
        Assert.All(ScopePanel.Column(null), cell => Assert.Equal("—", cell));
        Assert.Equal(5000, ScopePanel.MeasureCount(20000, Dt));
        Assert.Equal("Osciloscopio · CH2 113,7 Hz", ScopePanel.Tab([(0, null), (1, new ScopeMeasures(1, 0, 0.5, 0.7, 113.7, null, null))]));
        Assert.Equal("Osciloscopio", ScopePanel.Tab([]));
    }

    [Fact]
    public void Los_cursores_dan_sus_diferencias_y_la_frecuencia_entre_ellos()
    {
        Assert.Equal("Δt = 8,795 ms · 1/Δt = 113,7 Hz · ΔV = 3,208 V", ScopePanel.Cursors(new ScopeCursors(0.001, 0.009795, 0.076, 3.284)));
        Assert.Equal("Δt = 0,000 s · 1/Δt = — · ΔV = 0,000 V", ScopePanel.Cursors(new ScopeCursors(0.002, 0.002, 1, 1)));
        Assert.Equal("C1: t = 2,000 ms · 3,284 V", ScopePanel.Cursor(1, 0.002, 3.284));
    }

    [Fact]
    public void El_disparo_fija_la_ventana_en_un_flanco_y_sin_flanco_corre_libre()
    {
        var samples = Do(0.1);
        int window = 100;
        int start = ScopePanel.WindowStart(samples, ScopeEdge.Rising, 1.65, samples.Length, window);
        Assert.True(samples[start - 1] < 1.65 && samples[start] >= 1.65);
        Assert.True(start + window <= samples.Length);
        Assert.Equal(samples.Length - window, ScopePanel.WindowStart([.. Enumerable.Repeat(1.0, samples.Length)], ScopeEdge.Rising, 1.65, samples.Length, window));
        Assert.Equal(samples.Length - window, ScopePanel.WindowStart(null, ScopeEdge.Falling, 1.65, samples.Length, window));
    }

    private static ComponentDefinition Micro(string id) => new(id, id, "micros", "U",
        [new PinDefinition("G32", PinKind.Male, new Unicomp.Core.Geometry.Vector3(0, 0, 0), new Unicomp.Core.Geometry.Vector3(0, 1, 0), ["GPIO32", "32"], Adc: true), new PinDefinition("G27", PinKind.Male, new Unicomp.Core.Geometry.Vector3(0, 0, 0), new Unicomp.Core.Geometry.Vector3(0, 1, 0), ["GPIO27"], Adc: true)],
        new ElectricalSpec(ElectricalModel.Microcontroller) { Params = new Dictionary<string, double> { ["adcFullScale"] = 3.3, ["adcBits"] = 12, ["adcMin"] = 0.15, ["adcMax"] = 2.45 } },
        new SymbolDefinition(SymbolKind.Module));

    [Fact]
    public void El_ADC_del_ESP32_se_lee_como_lo_escribe_un_estudiante()
    {
        var esp = Micro("NodeMCU_32S");
        var reading = McuAdc.Read(esp, "G32", 0.5444)!.Value;
        Assert.Equal("GPIO32: 0,544 V → 676 cuentas (ADC1, 11 dB)", AdcText.Line(esp, esp.Pins[0], reading));
        var low = McuAdc.Read(esp, "G27", 0.0207)!.Value;
        Assert.Equal("GPIO27: 0,021 V → 26 cuentas (ADC2, 11 dB) · fuera de rango (0,150–2,450 V)", AdcText.Line(esp, esp.Pins[1], low));
        Assert.Null(AdcText.Esp32Unit(Micro("Arduino_Nano"), "GPIO32"));
        Assert.Null(AdcText.Esp32Unit(esp, "A0"));
    }

    [Fact]
    public void El_generador_ensena_solo_los_campos_de_cada_forma()
    {
        Assert.Equal(6, GeneratorFields.Shapes.Count);
        Assert.Equal((false, true, false, false, false), GeneratorFields.Uses(SignalShape.Dc));
        Assert.Equal((false, false, false, false, true), GeneratorFields.Uses(SignalShape.File));
        Assert.True(GeneratorFields.Uses(SignalShape.Pulse).Duty);
        Assert.False(GeneratorFields.Uses(SignalShape.Sine).Duty);
        var square = GeneratorFields.Build(SignalShape.Square, 1, 2, 1000, 25, "0 1");
        Assert.Equal(new SignalSpec(SignalShape.Square, 1, 2, 1000, 0.25), square);
        Assert.Equal(0, GeneratorFields.Build(SignalShape.Sine, double.NaN, 0, -5, 50, null).Frequency);
        Assert.Equal("2 puntos · 0,010 s", GeneratorFields.FileSummary(new SignalSpec(SignalShape.File, Table: "0 1\n0.01 2")));
        Assert.Equal("Generador · V1 seno ±2 V 50 Hz", GeneratorFields.Tab("V1", new SignalSpec(SignalShape.Sine, 2, 0, 50)));
        Assert.Equal("Generador", GeneratorFields.Tab(null, null));
    }
}
