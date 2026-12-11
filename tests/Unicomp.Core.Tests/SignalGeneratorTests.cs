// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Serialization;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Generador de señales: la forma de una fuente como dato del Circuit (SignalSpec), su viaje por montaje.json y el cambio en caliente.</summary>
public class SignalGeneratorTests
{
    private static readonly ComponentCatalog Catalog = TestCatalog.Create();

    private static Circuit.Circuit Generador(SignalSpec? signal)
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new ComponentInstance("V1", "fuente_dc", 5, Signal: signal));
        c.Components.Add(new ComponentInstance("R1", "resistencia_330"));
        c.Connect(new("V1", "+"), new("R1", "1"));
        c.Connect(new("V1", "-"), new("R1", "2"));
        return c;
    }

    [Fact]
    public void Cada_forma_vale_lo_que_dice_su_amplitud_offset_y_frecuencia()
    {
        Assert.Equal(2.5, new SignalSpec(SignalShape.Dc, Offset: 2.5).ToWaveform().Value(0.3));
        // Seno de 2 V de pico sobre 1 V a 50 Hz: cresta a T/4.
        Assert.Equal(3, new SignalSpec(SignalShape.Sine, 2, 1, 50).ToWaveform().Value(0.005), 9);
        // Cuadrada ±2 V sobre 1 V, 100 Hz, 25 % en alto.
        var square = new SignalSpec(SignalShape.Square, 2, 1, 100, Duty: 0.25).ToWaveform();
        Assert.Equal(3, square.Value(0.001));
        Assert.Equal(-1, square.Value(0.005));
        Assert.Equal(3, square.Value(0.011));
        // Triangular ±1 V a 10 Hz: valle en 0, cero a T/4, cresta a T/2.
        var triangle = new SignalSpec(SignalShape.Triangle, 1, 0, 10).ToWaveform();
        Assert.Equal(-1, triangle.Value(0), 9);
        Assert.Equal(0, triangle.Value(0.025), 9);
        Assert.Equal(1, triangle.Value(0.05), 9);
        Assert.Equal(0, triangle.Value(0.075), 9);
        // Pulso de 0 a 3,3 V con retardo.
        var pulse = new SignalSpec(SignalShape.Pulse, 3.3, 0, 1000, Duty: 0.5, Delay: 0.01).ToWaveform();
        Assert.Equal(0, pulse.Value(0.005));
        Assert.Equal(3.3, pulse.Value(0.0102));
        Assert.Equal(0, pulse.Value(0.0107));
    }

    [Fact]
    public void La_tabla_de_archivo_admite_espacios_tabulador_coma_y_cabecera()
    {
        var points = new SignalSpec(SignalShape.File, Table: "t v\n0 1.5\n1e-3\t2.5\r\n2e-3,3.5\n\n3e-3;4.5 sobra\n").Points();
        Assert.Equal([(0, 1.5), (1e-3, 2.5), (2e-3, 3.5), (3e-3, 4.5)], points);
        // Delay retrasa la tabla: hasta entonces vale su primer punto.
        var delayed = new SignalSpec(SignalShape.File, Delay: 0.05, Table: "0 1.5\n1e-3 2.5\n").ToWaveform();
        Assert.Equal(1.5, delayed.Value(0.02));
        Assert.Equal(2, delayed.Value(0.0505), 9);
    }

    [Fact]
    public void La_tabla_de_archivo_con_coma_decimal_se_lee_bien_si_las_columnas_van_con_otro_separador()
    {
        // Como lo guarda Excel en español: «;» o tabulador entre columnas y coma decimal.
        var points = new SignalSpec(SignalShape.File, Table: "t;v\n0,0015;2,5\n0,002\t-1,25\n0,003 4\n").Points();
        Assert.Equal([(0.0015, 2.5), (0.002, -1.25), (0.003, 4)], points);
    }

    [Fact]
    public void La_tabla_con_coma_y_espacio_entre_columnas_y_punto_decimal_se_lee()
    {
        var points = new SignalSpec(SignalShape.File, Table: "t, v\n0.0035, 5.5\n0.004,\t-1\n0.005,6\n").Points();
        Assert.Equal([(0.0035, 5.5), (0.004, -1), (0.005, 6)], points);
    }

    [Fact]
    public void El_retardo_de_un_seno_lo_deja_en_su_offset_hasta_entonces_y_asi_sale_en_el_deck()
    {
        // 50 Hz con 0,1 s de retardo son cinco periodos enteros: como desfase no hacía nada.
        var spec = new SignalSpec(SignalShape.Sine, 1, 2, 50, Delay: 0.1);
        var sine = spec.ToWaveform();
        Assert.Equal(2, sine.Value(0.005), 9);
        Assert.Equal(2, sine.Value(0.095), 9);
        Assert.Equal(3, sine.Value(0.105), 9);
        Assert.Equal(1, sine.Value(0.115), 9);
        Assert.Contains("SIN(2 1 50 0.1 0 0)", SpiceExporter.Export(Generador(spec), Catalog).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Piecewise_busca_igual_que_la_interpolacion_lineal_en_una_onda_de_12000_puntos()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Datos", "estacion", "hall_150kmh.txt");
        var signal = SignalSpec.FromFile(path);
        var points = signal.Points();
        Assert.Equal(12000, points.Length);
        var wave = signal.ToWaveform();
        Assert.Equal(points[0].Value, wave.Value(-1));
        Assert.Equal(points[^1].Value, wave.Value(points[^1].Time + 1));
        for (int i = 1; i < points.Length; i += 37)
        {
            var (t0, v0) = points[i - 1];
            var (t1, v1) = points[i];
            Assert.Equal(v1, wave.Value(t1), 12);
            Assert.Equal(v0 + (v1 - v0) * 0.3, wave.Value(t0 + (t1 - t0) * 0.3), 9);
        }
        // Un escalón (dos puntos en el mismo instante) vale el de después, como antes de la búsqueda binaria.
        var step = new Piecewise([(0, 0), (1, 0), (1, 5), (2, 5)]);
        Assert.Equal(0, step.Value(0.999));
        Assert.Equal(0, step.Value(1));
        Assert.Equal(5, step.Value(1.001));
    }

    [Fact]
    public void Una_fuente_con_senal_sigue_la_onda_en_el_simulador()
    {
        var sim = CircuitAnalysis.Simulation(Generador(new SignalSpec(SignalShape.Sine, 2, 1, 50)), Catalog);
        int node = sim.Nodes.Node(new("R1", "1"));
        for (int i = 0; i < 50; i++) sim.Simulator.Step(1e-4);
        Assert.Equal(3, sim.Simulator.Voltage(node), 6);
        // Sin señal sigue siendo la continua de Value.
        var dc = CircuitAnalysis.Simulation(Generador(null), Catalog);
        dc.Simulator.Step(1e-4);
        Assert.Equal(5, dc.Simulator.Voltage(dc.Nodes.Node(new("R1", "1"))), 9);
    }

    [Fact]
    public void La_senal_viaja_en_montaje_json_y_un_montaje_sin_ella_carga_igual()
    {
        var assembly = new Assembly { Circuit = Generador(new SignalSpec(SignalShape.File, Table: "0 1\n1e-3 2\n")) };
        string json = AssemblyJson.Write(assembly);
        Assert.Contains("\"signal\"", json, StringComparison.Ordinal);
        var back = AssemblyJson.Read(json);
        Assert.Equal(assembly.Circuit.Components[0], back.Circuit.Components[0]);
        Assert.Equal(1.5, back.Circuit.Components[0].Signal!.ToWaveform().Value(0.5e-3), 9);

        string old = AssemblyJson.Write(new Assembly { Circuit = Generador(null) });
        Assert.DoesNotContain("signal", old, StringComparison.Ordinal);
        Assert.Null(AssemblyJson.Read(old).Circuit.Components[0].Signal);
    }

    [Fact]
    public void La_senal_cambiada_en_caliente_arranca_en_el_instante_del_cambio()
    {
        using var live = new LiveSimulation(Catalog);
        live.Set(Generador(null));
        live.Advance(1);
        var pin = new PinRef("R1", "1");
        // Una tabla de 2 ms puesta con la simulación en t = 1 s se reproduce desde ahí: no se queda clavada en su último valor.
        live.SetSignal("V1", new SignalSpec(SignalShape.File, Table: "0 1\n1e-3 3\n2e-3 2\n"));
        Assert.Equal(3, live.Advance(0.001).Voltage(pin)!.Value, 6);
        Assert.Equal(2, live.Advance(0.005).Voltage(pin)!.Value, 6);
        // Un seno empieza su ciclo en el cambio: a un cuarto de periodo está en la cresta, sea cual sea el tiempo que lleve la simulación.
        var sine = new SignalSpec(SignalShape.Sine, 1, 0, 55.5);
        live.SetSignal("V1", sine);
        Assert.Equal(1, live.Advance(0.0045).Voltage(pin)!.Value, 3);
        // El circuito guardado conserva la señal tal cual: tras Reiniciar vuelve a empezar en t = 0.
        live.Reset();
        Assert.Equal(1, live.Advance(0.0045).Voltage(pin)!.Value, 3);
    }

    [Fact]
    public void La_senal_puesta_desde_la_sesion_va_en_caliente_se_guarda_se_deshace_y_sobrevive_a_la_siguiente_edicion()
    {
        var s = new EditorSession(Catalog);
        string v = s.Views.AddComponent("fuente_dc"), r = s.Views.AddComponent("resistencia_330");
        s.Views.Connect(new PinRef(v, "+"), new PinRef(r, "1"));
        s.Views.Connect(new PinRef(v, "-"), new PinRef(r, "2"));
        s.ViewsChanged();
        s.Settle();
        s.Live.Advance(0.02);
        int rebuilds = s.Live.Rebuilds;
        var sine = new SignalSpec(SignalShape.Sine, 2, 1, 50);

        s.SetSignal(v, sine);
        s.Settle();
        // En caliente: sin rearmar, y a un cuarto de periodo del cambio está en la cresta.
        Assert.Equal(3, s.Live.Advance(0.005).Voltage(new PinRef(r, "1"))!.Value, 6);
        Assert.Equal(rebuilds, s.Live.Rebuilds);
        // En el montaje: se guarda con él.
        Assert.Equal(sine, s.Views.Circuit.Component(v).Signal);
        Assert.Equal(sine, AssemblyJson.Read(AssemblyJson.Write(s.Views.Assembly)).Circuit.Component(v).Signal);
        // Una edición posterior rearma la simulación y la señal sigue ahí.
        s.Views.AddComponent("resistencia_330");
        s.ViewsChanged();
        s.Settle();
        Assert.Equal(3, s.Live.Advance(0.005).Voltage(new PinRef(r, "1"))!.Value, 6);
        // Y es un paso de deshacer.
        s.Undo();
        s.Undo();
        Assert.Null(s.Views.Circuit.Component(v).Signal);
        s.Settle();
        Assert.Equal(5, s.Live.Advance(0.005).Voltage(new PinRef(r, "1"))!.Value, 6);
        s.Redo();
        Assert.Equal(sine, s.Views.Circuit.Component(v).Signal);
    }

    [Fact]
    public void Los_avisos_ven_el_nivel_de_la_senal_y_no_el_valor_que_la_simulacion_ignora()
    {
        Circuit.Circuit Montaje(double? value, SignalSpec? signal)
        {
            var c = new Circuit.Circuit();
            c.Components.Add(new ComponentInstance("V1", "fuente_dc", value, Signal: signal));
            c.Components.Add(new ComponentInstance("U1", "esp32_devkit_30p"));
            c.Connect(new("V1", "+"), new("U1", "G4"));
            c.Connect(new("V1", "-"), new("U1", "GND"));
            return c;
        }
        bool Sobretension(Circuit.Circuit c) => CircuitAnalysis.Warnings(c, Catalog).Any(w => w.Code == "SOBRETENSION_PIN");
        // 3,3 V de valor con un pulso de 12 V: la simulación mete 12 V en un pin de 3,3 V.
        Assert.False(Sobretension(Montaje(3.3, null)));
        Assert.True(Sobretension(Montaje(3.3, new SignalSpec(SignalShape.Pulse, 12, 0, 1000))));
        Assert.True(Sobretension(Montaje(3.3, new SignalSpec(SignalShape.Sine, 2, 2, 50))));
        Assert.True(Sobretension(Montaje(3.3, new SignalSpec(SignalShape.File, Table: "0 1\n1e-3 9\n2e-3 0\n"))));
        // Los 5 V del catálogo con un pulso de 3,3 V: no hay sobretensión que avisar.
        Assert.True(Sobretension(Montaje(null, null)));
        Assert.False(Sobretension(Montaje(null, new SignalSpec(SignalShape.Pulse, 3.3, 0, 1000))));
        Assert.Equal(3.3, Warnings.WarningFixes.SupplyVolts(Montaje(null, new SignalSpec(SignalShape.Pulse, 3.3, 0, 1000)), Catalog));
    }

    [Fact]
    public void La_etiqueta_y_la_lista_de_materiales_ensenan_la_senal_y_cambiar_el_valor_la_quita()
    {
        var def = Catalog.Get("fuente_dc");
        var sine = new ComponentInstance("V1", "fuente_dc", 5, Signal: new SignalSpec(SignalShape.Sine, 2, 1, 50));
        Assert.Equal("seno ±2 V 50 Hz", Schematic.SymbolShapes.LabelText(def, sine));
        Assert.Equal("5 V", Schematic.SymbolShapes.LabelText(def, sine with { Signal = null }));
        Assert.Equal("pulso 3,3 V 1 kHz", new SignalSpec(SignalShape.Pulse, 3.3, 0, 1000).Label());
        Assert.Equal("archivo", new SignalSpec(SignalShape.File, Table: "0 1\n").Label());
        Assert.Equal("2,5 V", new SignalSpec(SignalShape.Dc, Offset: 2.5).Label());

        var s = new EditorSession(Catalog);
        string v = s.Views.AddComponent("fuente_dc"), other = s.Views.AddComponent("fuente_dc");
        s.Views.SetSignal(v, sine.Signal);
        var bom = Bom.BillOfMaterials.Build(s.Views.Circuit, s.Views.Layout, Catalog).Components;
        Assert.Equal("seno ±2 V 50 Hz", bom.Single(l => l.References.Contains(v)).Value);
        Assert.Equal("5 V", bom.Single(l => l.References.Contains(other)).Value);
        Assert.Contains("seno ±2 V 50 Hz", Schematic.SvgWriter.Write(s.Views.Circuit, s.Views.Schematic, Catalog), StringComparison.Ordinal);

        // Confirmar el mismo valor no toca la señal; escribir otro la convierte en una continua de ese valor.
        Assert.True(s.Views.SetValue(v, null));
        Assert.NotNull(s.Views.Circuit.Component(v).Signal);
        Assert.True(s.Views.SetValue(v, 12));
        Assert.Equal(new ComponentInstance(v, "fuente_dc", 12) { Uid = s.Views.Circuit.Component(v).Uid }, s.Views.Circuit.Component(v));
        s.Views.Undo();
        Assert.Equal(sine.Signal, s.Views.Circuit.Component(v).Signal);
    }

    [Fact]
    public void La_tabla_de_un_archivo_se_guarda_normalizada_y_con_tope_de_puntos()
    {
        string path = Path.Combine(Path.GetTempPath(), $"unicomp-senal-{Guid.NewGuid():N}.txt");
        try
        {
            // Lo que viaja en montaje.json (y en cada instantánea de deshacer) son los puntos, no el texto del archivo: sin cabecera, con punto decimal y sin ceros ni signos de relleno.
            File.WriteAllText(path, "t;v\r\n0,000000e+00;1,500000e+00\r\n1,000000e-03;2,500000e+00\r\n");
            var signal = SignalSpec.FromFile(path);
            Assert.Equal("0 1.5\n0.001 2.5", signal.Table);
            Assert.Equal([(0, 1.5), (0.001, 2.5)], signal.Points());

            File.WriteAllLines(path, Enumerable.Range(0, SignalSpec.MaxFilePoints + 1).Select(i => $"{i} 1"));
            Assert.Throws<InvalidDataException>(() => SignalSpec.FromFile(path));
        }
        finally { File.Delete(path); }
        string hall = Path.Combine(AppContext.BaseDirectory, "Datos", "estacion", "hall_150kmh.txt");
        Assert.True(SignalSpec.FromFile(hall).Table!.Length < 0.8 * new FileInfo(hall).Length);
    }

    [Fact]
    public void El_historial_de_deshacer_olvida_los_pasos_mas_viejos_al_pasar_su_tope_y_cada_edicion_cuenta_lo_que_pesa()
    {
        var history = new EditHistory { Budget = 1000 };
        int state = 0;
        for (int i = 1; i <= 5; i++)
        {
            int before = state, after = i;
            history.Execute($"paso {i}", () => state = after, () => state = before, cost: 400);
        }
        // Caben dos pasos de 400: se deshacen el 5 y el 4, y el 3 ya no está.
        Assert.Equal(800, history.Cost);
        // El caos sabe así que deshacerlo todo ya no llega al principio.
        Assert.Equal(3, history.Forgotten);
        history.Undo();
        history.Undo();
        Assert.Equal(3, state);
        Assert.False(history.CanUndo);
        history.Redo();
        Assert.Equal(4, state);
        // Un paso que por sí solo pasa del tope se conserva: siempre se puede deshacer lo último.
        history.Execute("grande", () => state = 9, () => state = 4, cost: 5000);
        Assert.True(history.CanUndo);
        history.Undo();
        Assert.Equal(4, state);
        Assert.False(history.CanUndo);

        // Las ediciones del montaje pesan sus dos instantáneas, y el historial de las vistas tiene tope.
        var s = new EditorSession(Catalog);
        string v = s.Views.AddComponent("fuente_dc");
        long empty = s.Views.History.Cost;
        s.Views.SetSignal(v, new SignalSpec(SignalShape.File, Table: string.Join('\n', Enumerable.Range(0, 5000).Select(i => $"{i} 1"))));
        Assert.True(s.Views.History.Cost - empty > s.Views.Snapshot.Length);
        Assert.Equal(CircuitViews.HistoryBudget, s.Views.History.Budget);
    }

    [Fact]
    public void Cambiar_la_senal_en_caliente_no_rearma_ni_vuelve_a_cero()
    {
        using var live = new LiveSimulation(Catalog);
        var circuit = Generador(null);
        live.Set(circuit);
        var before = live.Advance(0.01);
        Assert.Equal(5, before.Voltage(new PinRef("R1", "1"))!.Value, 9);
        int rebuilds = live.Rebuilds;

        live.SetSignal("V1", new SignalSpec(SignalShape.Square, 1, 2, 100));
        var after = live.Advance(0.0012);
        Assert.Equal(rebuilds, live.Rebuilds);
        Assert.Equal(0.0112, after.Time, 6);
        Assert.Equal(3, after.Voltage(new PinRef("R1", "1"))!.Value, 9);
        // Tras Reiniciar el circuito guardado conserva la señal nueva.
        live.Reset();
        Assert.Equal(3, live.Advance(0.0012).Voltage(new PinRef("R1", "1"))!.Value, 9);
    }
}
