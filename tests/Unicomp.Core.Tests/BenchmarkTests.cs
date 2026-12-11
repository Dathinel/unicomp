// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Diagnostics;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>Cifras de partida de la fase 4 (diseno.md, tarea 0.2): lo que cuesta cada edición con 20 piezas y 30 cables. Las cifras van a la salida de la prueba; los límites son holgados para que falle una regresión grande, no el ruido de la máquina.</summary>
[Collection(Name)]
public class BenchmarkTests(ITestOutputHelper output)
{
    /// <summary>Corren solas, tras las paralelas: con las 1200 de Core al lado, reordenar pasaba de 84 a 436–867 ms aun con la CPU libre.</summary>
    public const string Name = "Rendimiento";

    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class Alone;

    private const int Repeats = 1000;
    private const int Branches = 9;

    /// <summary>Fuente, pulsador y 9 ramas de resistencia + LED en paralelo (20 piezas), cableadas pin a pin (30 cables), con la guía que las describe paso a paso.</summary>
    private static (Circuit.Circuit Circuit, Guide Guide) BigScene()
    {
        var c = new Circuit.Circuit();
        var g = new Guide { Title = "Nueve LED" };
        void Place(string reference, string id) { c.Components.Add(new ComponentInstance(reference, id)); g.Steps.Add(new(GuideStepKind.Place, reference, reference, id)); }
        void Connect(string from, string to) { c.Connect(GuideStep.ParsePin(from), GuideStep.ParsePin(to)); g.Steps.Add(new(GuideStepKind.Connect, from + "→" + to, From: from, To: to)); }
        Place("V1", "fuente_dc");
        Place("S1", "pulsador_6x6");
        Connect("V1.+", "S1.1");
        Connect("V1.+", "S1.3");
        for (int k = 1; k <= Branches; k++)
        {
            Place($"R{k}", "resistencia_330");
            Place($"D{k}", "led_5mm_rojo");
            Connect("S1.2", $"R{k}.1");
            Connect($"R{k}.2", $"D{k}.A");
            Connect($"D{k}.K", "V1.-");
        }
        Connect("D1.K", "D2.K");
        g.Steps.Add(new(GuideStepKind.Check, "Comprueba."));
        return (c, g);
    }

    private static double MicrosecondsEach(Action action, int repeats = Repeats)
    {
        // Calentar hasta que el JIT promueva el método: la primera versión sin optimizar tarda varias veces más y el AOT publicado sale optimizado.
        for (var warm = Stopwatch.StartNew(); warm.ElapsedMilliseconds < 150;) action();
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < repeats; i++) action();
        return clock.Elapsed.TotalMilliseconds * 1000 / repeats;
    }

    /// <summary>D-012: sin nada colocado a mano, cada cambio del circuito reordena el esquema entero en el hilo de la interfaz. Lo que cuesta con la estación (28 piezas, 58 cables lógicos).</summary>
    [Fact]
    public void Coste_de_reordenar_el_esquema_de_la_estacion()
    {
        var catalog = StationCircuit.Catalog();
        var circuit = StationCircuit.Build();
        var schematic = new Schematic.Schematic();
        void Relayout() => Schematic.AutoLayoutSchematic.Relayout(circuit, schematic, catalog);
        var ms = MicrosecondsEach(Relayout, 20) / 1000;
        var before = GC.GetAllocatedBytesForCurrentThread();
        Relayout();
        var megabytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 1048576.0;
        output.WriteLine($"[Core Debug, estación] reordenar el esquema {ms:0.0} ms y {megabytes:0.0} MB por cambio del circuito");
        // En Debug ronda los 85 ms (unos 20 en Release): el margen solo caza una regresión grande.
        Assert.True(ms < 400, $"Reordenar el esquema tarda {ms:0.0} ms (margen: 400 ms)");
        // Cada búsqueda de camino reservaba dos tablas del tamaño de la rejilla: 16 MB de basura por edición.
        Assert.True(megabytes < 6, $"Reordenar el esquema reserva {megabytes:0.0} MB (margen: 6 MB)");
    }

    [Fact]
    public void Coste_de_edicion_3D_completa_con_20_piezas_y_30_cables()
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        CircuitViews BuildScene()
        {
            var scene = new CircuitViews(catalog);
            var board = scene.Layout.NewBoard()!;
            var supply = scene.AddComponent("Fuente_12V_5A");
            var button = scene.AddComponent("Pulsador_6x6", anchor3D: new Hole("e", 32), rotation3D: 90);
            scene.Connect3D(Terminal.Of(new PinRef(supply, "+V1")), Terminal.Of(new PinRef(button, "1")), "rojo");
            scene.Connect3D(Terminal.Of(new PinRef(button, "2")), Terminal.Of(board.NearestRailHole("top+", 32)), "rojo");
            scene.Connect3D(Terminal.Of(new PinRef(supply, "-V1")), Terminal.Of(board.NearestRailHole("top-", 3)), "negro");
            for (var k = 0; k < Branches; k++)
            {
                var b = 7 * k + 1;
                scene.AddComponent("Resistencia_330", anchor3D: new Hole("c", b));
                scene.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", b + 5));
                scene.Connect3D(Terminal.Of(board.NearestRailHole("top+", b)), Terminal.Of(new Hole("a", b)), "rojo");
                scene.Connect3D(Terminal.Of(new Hole("e", b + 4)), Terminal.Of(new Hole("e", b + 5)), "amarillo");
                scene.Connect3D(Terminal.Of(new Hole("a", b + 6)), Terminal.Of(board.NearestRailHole("top-", b + 6)), "negro");
            }
            return scene;
        }

        var views = BuildScene();
        Assert.Equal(20, views.Circuit.Components.Count);
        Assert.Equal(30, views.Layout.Wires.Count);
        // Como --medir: 20 colocaciones y 30 conexiones, con historial y Reconcile/Fill.
        var buildMs = MicrosecondsEach(() => views = BuildScene(), 10) / 1000 / 50;
        var resistor = views.Circuit.Components.First(c => c.DefinitionId == "Resistencia_330").Reference;
        var alternate = false;
        var moveMs = MicrosecondsEach(() =>
        {
            alternate = !alternate;
            views.Place3D(resistor, new Hole(alternate ? "d" : "c", 1));
        }, 100) / 1000;
        output.WriteLine($"[Core Debug, catálogo real, 20 piezas y 30 cables] edición 3D al montar {buildMs:0.00} ms (10 montajes, 50 ediciones cada uno) · Place3D {moveMs:0.00} ms (100 movimientos)");
        Assert.Equal(20, views.Circuit.Components.Count);
        Assert.Equal(30, views.Layout.Wires.Count);
        Assert.Empty(views.PendingConnections());
        Assert.True(buildMs < 20, $"La edición 3D al montar tarda {buildMs:0.00} ms (margen: 20 ms)");
        Assert.True(moveMs < 20, $"Place3D tarda {moveMs:0.00} ms (margen: 20 ms)");
    }

    /// <summary>La misma escena clavada en la Protoboard_830 por el camino de la app (deshacer, reconciliación, avisos): lo que cuesta cada edición y alternar el pulsador.</summary>
    [Fact]
    public void Coste_de_editar_y_alternar_el_pulsador_con_20_piezas_en_la_protoboard()
    {
        var catalog = TestCatalog.Create();
        var session = new EditorSession(catalog);
        var views = session.Views;
        var board = session.Board;
        string supply = views.AddComponent("fuente_dc");
        // Girado 90° desde e32 el pulsador cruza el canal: contactos 1/3 en la columna 32 y 2/4 en la 39, sin patas de las ramas.
        string button = views.AddComponent("pulsador_6x6", anchor3D: new Hole("e", 32), rotation3D: 90);
        views.Connect3D(Terminal.Of(new PinRef(supply, "+")), Terminal.Of(new PinRef(button, "1")));
        views.Connect3D(Terminal.Of(new PinRef(button, "2")), Terminal.Of(board.NearestRailHole("top+", 39)));
        views.Connect3D(Terminal.Of(new PinRef(supply, "-")), Terminal.Of(board.NearestRailHole("top-", 3)));
        for (int k = 0; k < Branches; k++)
        {
            int b = 7 * k + 1;
            views.AddComponent("resistencia_330", anchor3D: new Hole("c", b));
            views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", b + 5)); // K en b+5, A en b+6
            views.Connect3D(Terminal.Of(board.NearestRailHole("top+", b)), Terminal.Of(new Hole("a", b)));
            views.Connect3D(Terminal.Of(new Hole("e", b + 4)), Terminal.Of(new Hole("e", b + 6)));
            views.Connect3D(Terminal.Of(new Hole("a", b + 5)), Terminal.Of(board.NearestRailHole("top-", b + 5)));
        }
        session.ViewsChanged();
        session.Settle();
        Assert.Equal(20, views.Circuit.Components.Count);
        Assert.Equal(30, views.Layout.Wires.Count);
        Assert.Empty(session.Warnings);

        bool closed = false;
        int leds = 0;
        double toggleUs = MicrosecondsEach(() =>
        {
            closed = !closed;
            views.SetClosed(button, closed);
            session.ViewsChanged();
            leds = session.Live.Advance(LiveSimulation.StepSeconds).Leds.Count(l => l.Value.State == LedState.On);
            Assert.Equal(closed ? Branches : 0, leds);
        }, 50);
        double editUs = MicrosecondsEach(() => views.Connect3D(Terminal.Of(new Hole("h", 50)), Terminal.Of(new Hole("h", 60))), 50);
        double netsUs = MicrosecondsEach(() => AutoPlace3D.Nets(views.Circuit, views.Layout, catalog), 100);
        double warningsUs = MicrosecondsEach(() => CircuitAnalysis.Warnings(views.Circuit, catalog, views.Layout), 100);
        double jsonUs = MicrosecondsEach(() => AssemblyJson.Read(AssemblyJson.Write(views.Assembly)), 100);
        // C1: lo que paga el hilo que edita (la App) por edición, sin esperar los avisos ni la guía, frente a la edición más el análisis entero.
        session.OpenGuide(BigScene().Guide);
        double threadUs = MicrosecondsEach(() => { views.Connect3D(Terminal.Of(new Hole("i", 50)), Terminal.Of(new Hole("i", 60))); session.ViewsChanged(); }, 50);
        double settledUs = MicrosecondsEach(() => { views.Connect3D(Terminal.Of(new Hole("j", 50)), Terminal.Of(new Hole("j", 60))); session.ViewsChanged(); session.Settle(); }, 50);
        output.WriteLine($"[20 piezas en la protoboard] alternar pulsador {toggleUs / 1000:0.00} ms · Connect3D {editUs / 1000:0.00} ms · AutoPlace3D.Nets {netsUs / 1000:0.00} ms · avisos con Layout3D {warningsUs / 1000:0.00} ms · JSON del montaje ida y vuelta {jsonUs / 1000:0.00} ms · edición en el hilo del editor {threadUs / 1000:0.00} ms (con avisos y guía en segundo plano terminados: {settledUs / 1000:0.00} ms)");
        Assert.True(toggleUs < 200_000, $"Alternar el pulsador tarda {toggleUs / 1000:0} ms");
        Assert.True(threadUs < 20_000, $"La edición bloquea el hilo {threadUs / 1000:0.00} ms");
    }

    [Fact]
    public void Cifras_de_partida_con_20_piezas_y_30_cables()
    {
        var catalog = TestCatalog.Create();
        var (circuit, guide) = BigScene();
        Assert.Equal(20, circuit.Components.Count);
        Assert.Equal(30, circuit.Wires.Count);
        Assert.True(GuideRunner.Evaluate(guide, circuit, catalog).Complete);

        double guideUs = MicrosecondsEach(() => GuideRunner.Evaluate(guide, circuit, catalog));
        var board = new Breadboard(BreadboardKind.Points830);
        var point = board.Position(new Hole("e", 40)) + new Vector3(0.0007f, 0, 0.0004f);
        // El mejor de cinco: una llamada de menos de un microsegundo se mide mal si el sistema la interrumpe.
        double holeUs = Enumerable.Range(0, 5).Min(_ => MicrosecondsEach(() => board.NearestHole(point)));
        double bruteUs = Enumerable.Range(0, 5).Min(_ => MicrosecondsEach(() => BreadboardTests.NearestHoleByBruteForce(board, point)));
        double rebuildUs = MicrosecondsEach(() => CircuitAnalysis.Simulation(circuit, catalog).Simulator.Step(LiveSimulation.StepSeconds));
        var warm = CircuitAnalysis.Simulation(circuit, catalog).Simulator;
        double stepUs = MicrosecondsEach(() => warm.Step(LiveSimulation.StepSeconds));
        double warningsUs = MicrosecondsEach(() => CircuitAnalysis.Warnings(circuit, catalog));
#if DEBUG
        const string build = "Debug";
#else
        const string build = "Release";
#endif
        output.WriteLine($"[{build}, {Repeats} repeticiones] GuideProgress {guideUs:0} µs · NearestHole {holeUs:0.00} µs (recorriendo los 830 huecos: {bruteUs:0} µs) · rearmar MNA + paso {rebuildUs:0} µs · paso {stepUs:0.0} µs · avisos {warningsUs:0} µs");

        Assert.True(guideUs < 50_000, $"GuideProgress tarda {guideUs:0} µs por edición");
        Assert.True(holeUs < 10, $"NearestHole tarda {holeUs:0.00} µs");
        Assert.True(holeUs * 10 <= bruteUs, $"NearestHole ({holeUs:0.00} µs) no baja de la décima parte de recorrer los huecos ({bruteUs:0} µs)");
        Assert.True(rebuildUs < 50_000, $"Rearmar el MNA tarda {rebuildUs:0} µs");
    }
}
