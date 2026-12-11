// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Schematic;

namespace Unicomp.Core.Tests;

/// <summary>El esquema de un circuito real (la estación meteorológica, 28 piezas) tiene que leerse como el de Proteus: sin solapes, con masas y alimentaciones como símbolos y con muchos menos cruces y cable que antes. Deja los SVG en dist\esquemas-prueba para verlos.</summary>
public class StationSchematicTests
{
    // Cifras del esquema antes de esta rama (commit 2899759, una sola columna de 28 símbolos): puntos donde se tocan cables de redes distintas y largo de cable.
    private const int CrossingsBefore = 1015;
    private const float LengthBefore = 2922.5f;

    private static string Output
    {
        get
        {
            var folder = Path.Combine(StudentTestSupport.Root, "dist", "esquemas-prueba");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    private static (Circuit.Circuit Circuit, Schematic.Schematic Schematic, ComponentCatalog Catalog) Station()
    {
        var catalog = StationCircuit.Catalog();
        var circuit = StationCircuit.Build();
        var schematic = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(circuit, schematic, catalog);
        return (circuit, schematic, catalog);
    }

    private static bool Overlap((Point2 Min, Point2 Max) a, (Point2 Min, Point2 Max) b) => a.Min.X < b.Max.X && a.Max.X > b.Min.X && a.Min.Y < b.Max.Y && a.Max.Y > b.Min.Y;

    [Fact]
    public void The_station_has_no_overlapping_symbols_or_labels_and_far_fewer_crossings_and_wire_than_before()
    {
        var (circuit, schematic, catalog) = Station();
        File.WriteAllText(Path.Combine(Output, "estacion.svg"), SvgWriter.Write(circuit, schematic, catalog));
        var nets = new SchematicNets(circuit, catalog);
        var boxes = schematic.Symbols.Select(s => (Symbol: s, Boxes: nets.Boxes(s))).ToList();
        foreach (var a in boxes)
            foreach (var b in boxes.Where(b => b.Symbol != a.Symbol))
            {
                var name = $"{a.Symbol.Reference}:{a.Symbol.Unit} con {b.Symbol.Reference}:{b.Symbol.Unit}";
                Assert.False(Overlap(a.Boxes.Body, b.Boxes.Body), $"se pisan los símbolos {name}");
                Assert.False(Overlap(a.Boxes.Label, b.Boxes.Body), $"el rótulo pisa el símbolo: {name}");
                Assert.False(Overlap(a.Boxes.Label, b.Boxes.Label), $"se pisan los rótulos de {name}");
            }
        foreach (var w in schematic.Wires)
            Assert.DoesNotContain(boxes, b => AutoLayoutSchematic.Crosses(w, nets.Shape(b.Symbol).Bounds(b.Symbol)));

        var (crossings, length) = SchematicMetrics.Wires(circuit, schematic);
        File.WriteAllText(Path.Combine(Output, "estacion.txt"), $"antes: cruces={CrossingsBefore} largo={LengthBefore}\nahora: cruces={crossings} largo={length} cables={schematic.Wires.Count} de {circuit.Wires.Count} (el resto, masas y alimentaciones), partidos en etiquetas={schematic.Wires.Count(w => w.Gap > 0)}\n");
        // Cotas pegadas a lo medido (1 cruce, 97,5 de largo), con algo de holgura: una regresión real las rompe. Lo que llega al micro va siempre por etiqueta (un solo
        // criterio); fuera de eso, partir más cables bajaría cruces y largo a costa de no dibujar las conexiones.
        Assert.InRange(crossings, 0, 3);
        Assert.True(length <= 115, $"{length} de cable");
        var toMicro = circuit.Wires.Where(w => w.A.Component == "U3" || w.B.Component == "U3").Select(w => w.Id).ToHashSet();
        Assert.All(schematic.Wires.Where(w => toMicro.Contains(w.WireId)), w => Assert.True(w.Gap > 0, $"{w.WireId} llega al micro con cable"));
        Assert.True(schematic.Wires.Count(w => w.Gap > 0 && !toMicro.Contains(w.WireId)) <= 1, "demasiados cables partidos en etiquetas");
        Assert.DoesNotContain(circuit.Wires, w => !nets.IsPort(w) && schematic.Wires.All(s => s.WireId != w.Id));
    }

    [Fact]
    public void Ground_and_supply_nets_are_symbols_on_each_pin_not_wires()
    {
        var (circuit, schematic, catalog) = Station();
        var nets = new SchematicNets(circuit, catalog);
        var ports = schematic.Symbols.SelectMany(nets.Ports).ToList();
        // GND (15 pines), 3,3 V (12) y la entrada de 5 V del micro (3): un símbolo por pin y ningún cable. El rótulo es la tensión, no el nombre del pin (5V), con fuente o sin ella.
        Assert.Equal(15, ports.Count(p => p.Kind == PortKind.Ground));
        Assert.Equal(12, ports.Count(p => p is { Kind: PortKind.Power, Label: "3,3 V" }));
        Assert.Equal(3, ports.Count(p => p is { Kind: PortKind.Power, Label: "5 V" }));
        Assert.DoesNotContain(schematic.Wires, w => nets.IsPort(circuit.Wires.First(c => c.Id == w.WireId)));
        // El Circuit no cambia: sus 58 cables lógicos siguen ahí.
        Assert.Equal(58, circuit.Wires.Count);
    }

    [Fact]
    public void Each_op_amp_channel_is_its_own_triangle_and_the_micro_shows_only_its_wired_pins()
    {
        var (circuit, schematic, catalog) = Station();
        var nets = new SchematicNets(circuit, catalog);
        Assert.Equal(2, schematic.Symbols.Count(s => s.Reference == "U1"));
        var a = nets.Shape(schematic.SymbolOf("U1", 0)!);
        var b = nets.Shape(schematic.SymbolOf("U1", 1)!);
        Assert.Equal(["3", "2", "1", "8", "4"], a.Pins.Select(p => p.Name));
        Assert.Equal(["5", "6", "7"], b.Pins.Select(p => p.Name));
        Assert.Equal("U1:B", nets.Texts(schematic.SymbolOf("U1", 1)!).Reference);
        // El ESP32 usa 8 de sus 30 pines: la caja mide lo que ocupan, no 15 filas.
        var micro = schematic.SymbolOf("U3")!;
        Assert.True(micro.Compact);
        Assert.Equal(8, nets.Shape(micro).Pins.Count);
        var (min, max) = nets.Shape(micro).Bounds(micro);
        Assert.True(max.Y - min.Y <= 8);
        // Las señales entran por la izquierda del micro: lo que se las entrega queda a su izquierda.
        Assert.All(schematic.Symbols.Where(s => s.Reference is "U1" or "NTC1" or "LDR1" or "RD1" or "RD3"), s => Assert.True(s.Position.X < micro.Position.X));
        Assert.True(schematic.SymbolOf("NTC1")!.Position.X < schematic.SymbolOf("U1")!.Position.X);
        Assert.True(schematic.SymbolOf("U1")!.Position.X < schematic.SymbolOf("RD1")!.Position.X);
    }

    [Fact]
    public void Wires_of_one_net_share_a_trunk_and_meet_at_junction_dots()
    {
        var (circuit, schematic, catalog) = Station();
        var nets = new SchematicNets(circuit, catalog);
        Assert.NotEmpty(nets.Junctions(schematic));
        // Ninguna unión cae donde solo pasa un cable de su red sin más.
        var points = schematic.Wires.SelectMany(w => w.Points).ToHashSet();
        var pins = schematic.Symbols.SelectMany(s => nets.Shape(s).Pins.Select(p => s.ToWorld(p.End))).ToHashSet();
        Assert.All(nets.Junctions(schematic), j => Assert.True(points.Contains(j) || pins.Contains(j) || OnWire(schematic, j)));
    }

    private static bool OnWire(Schematic.Schematic schematic, Point2 p) =>
        schematic.Wires.SelectMany(w => w.Drawn()).Any(s => MathF.Min(s.A.X, s.B.X) <= p.X && p.X <= MathF.Max(s.A.X, s.B.X) && MathF.Min(s.A.Y, s.B.Y) <= p.Y && p.Y <= MathF.Max(s.A.Y, s.B.Y));

    [Fact]
    public void The_simulated_station_shows_on_the_schematic_the_voltages_of_the_netlist()
    {
        // Alimentada por el pin de 5 V (el USB del ESP32): las tensiones que el esquema rotula son las de ESPERADO.md a 20 °C y 10 lx.
        var catalog = StationCircuit.Catalog();
        var circuit = StationCircuit.Build();
        circuit.Components.Add(new ComponentInstance("V1", "Fuente_12V_5A", 5));
        circuit.Connect(new PinRef("V1", "+V1"), new PinRef("U3", "5V"));
        circuit.Connect(new PinRef("V1", "-V1"), new PinRef("U3", "GND"));
        var schematic = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(circuit, schematic, catalog);
        using var live = new Editor.LiveSimulation(catalog);
        live.Set(circuit);
        var snapshot = live.Advance(0.05);
        File.WriteAllText(Path.Combine(Output, "estacion-simulada.svg"), SvgWriter.Write(circuit, schematic, catalog, live: snapshot));
        var texts = SchematicDrawing.Build(circuit, schematic, catalog, snapshot).OfType<DrawText>().Where(t => t.Ink == Ink.Live).Select(t => t.Text).ToList();
        Assert.InRange(snapshot.Voltage(new PinRef("U3", "G35"))!.Value, 1.64, 1.66);
        Assert.InRange(snapshot.Voltage(new PinRef("U3", "G32"))!.Value, 0.52, 0.56);
        Assert.InRange(snapshot.Voltage(new PinRef("U3", "G33"))!.Value, 0.48, 0.52);
        foreach (var pin in new[] { "G32", "G33", "G35" })
            Assert.Contains(Editor.Measurement.Format(snapshot.Voltage(new PinRef("U3", pin))!.Value, "V"), texts);
        // La fuente cableada por +V1 y -V1 no enseña sus otros bornes sueltos (+V2, -V2), que parecían pines de nadie.
        Assert.Equal(["+V1", "-V1"], new SchematicNets(circuit, catalog).Shape(schematic.SymbolOf("V1")!).Pins.Select(p => p.Name));
        // Con la fuente puesta la alimentación se llama igual que sin ella.
        Assert.All(schematic.Symbols.SelectMany(new SchematicNets(circuit, catalog).Ports).Where(p => p.Kind == PortKind.Power), p => Assert.Contains(p.Label, new[] { "5 V", "3,3 V" }));
    }

    [Fact]
    public void Until_the_student_arranges_something_the_schematic_is_laid_out_again_on_every_circuit_change()
    {
        // Montado pieza a pieza y cableado después (como en el 3D), el esquema queda igual que colocado de golpe: fuente, resistencia y LED en fila, no en columna.
        var views = new Sync.CircuitViews(TestCatalog.Create());
        var v = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330");
        var led = views.AddComponent("led_5mm_rojo");
        views.Connect(new PinRef(v, "+"), new PinRef(r, "1"));
        views.Connect(new PinRef(r, "2"), new PinRef(led, "A"));
        views.Connect(new PinRef(led, "K"), new PinRef(v, "-"));
        var batch = new Schematic.Schematic();
        AutoLayoutSchematic.Fill(views.Circuit, batch, views.Catalog);
        Assert.Equal(batch.Symbols.Select(s => (s.Reference, s.Position)).Order(), views.Schematic.Symbols.Select(s => (s.Reference, s.Position)).Order());
        Assert.True(views.Schematic.SymbolOf(v)!.Position.X < views.Schematic.SymbolOf(r)!.Position.X && views.Schematic.SymbolOf(r)!.Position.X < views.Schematic.SymbolOf(led)!.Position.X);
        Assert.False(views.Schematic.Manual);

        // En cuanto mueve un símbolo, lo suyo se respeta: lo nuevo se coloca sin tocar lo demás (D-001).
        views.MoveSymbol(r, new Point2(40, 40));
        var led2 = views.AddComponent("led_5mm_rojo");
        views.Connect(new PinRef(r, "2"), new PinRef(led2, "A"));
        Assert.True(views.Schematic.Manual);
        Assert.Equal(new Point2(40, 40), views.Schematic.SymbolOf(r)!.Position);
        Assert.Equal(batch.SymbolOf(led)!.Position, views.Schematic.SymbolOf(led)!.Position);

        // «Ordenar todo» lo deja otra vez en automático y deshacer devuelve lo colocado a mano.
        views.RelayoutSchematic();
        Assert.False(views.Schematic.Manual);
        Assert.NotEqual(new Point2(40, 40), views.Schematic.SymbolOf(r)!.Position);
        views.Undo();
        Assert.Equal(new Point2(40, 40), views.Schematic.SymbolOf(r)!.Position);

        // Un montaje guardado antes de la v3 pudo ordenarlo el alumno: al abrirlo no se reordena.
        var old = Serialization.AssemblyJson.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Datos", "montaje-v1.json")));
        Assert.True(old.Schematic.Manual);
    }

    [Fact]
    public void The_guides_draw_without_overlaps_and_leave_their_svg()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(StudentTestSupport.Root, "guias"), "*.json"))
        {
            var views = StudentTestSupport.CompleteGuide(Path.GetFileName(file)).Views;
            File.WriteAllText(Path.Combine(Output, Path.GetFileNameWithoutExtension(file) + ".svg"), SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog));
            var (symbols, wires) = AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog);
            Assert.True(symbols.Count == 0 && wires.Count == 0, $"{Path.GetFileName(file)}: se pisan {string.Join(", ", symbols.Concat(wires))}");
            Assert.Empty(views.PendingConnections());
            // Con micro, la hoja sale apaisada como la de Proteus, también con la fuente y el canal sin usar (la esquina).
            var (width, height) = Sheet(views);
            if (views.Circuit.Components.Any(c => views.Catalog.Get(c.DefinitionId).Electrical.Model == ElectricalModel.Microcontroller))
                Assert.True(width >= height, $"{Path.GetFileName(file)}: la hoja mide {width} × {height}");
        }
    }

    private static (float Width, float Height) Sheet(Sync.CircuitViews views)
    {
        var svg = SvgWriter.Write(views.Circuit, views.Schematic, views.Catalog);
        var box = svg[(svg.IndexOf("viewBox=\"", StringComparison.Ordinal) + 9)..].Split('"')[0].Split(' ').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        return (box[2] / SvgWriter.Scale, box[3] / SvgWriter.Scale);
    }

    [Fact]
    public void A_short_straight_wire_to_the_micro_is_one_wire_not_two_facing_labels()
    {
        // esp32-fc51: U2.OUT queda a 4 pasos de G34, en línea recta; dos etiquetas G34 cara a cara se pisarían.
        var views = StudentTestSupport.CompleteGuide("esp32-fc51.json").Views;
        Assert.DoesNotContain(new SchematicNets(views.Circuit, views.Catalog).Flags(views.Schematic), f => f.Text == "G34");
        var signal = views.Circuit.Wires.Single(w => w.A.Pin == "G34" || w.B.Pin == "G34");
        Assert.Equal(0, views.Schematic.Wires.Single(w => w.WireId == signal.Id).Gap);
    }

    [Fact]
    public void The_station_guide_fits_a_smaller_landscape_sheet_than_the_stacked_blocks()
    {
        // Antes los bloques salían apilados en una columna con el micro a un lado: la hoja ocupada medía 43,6 × 66 de rejilla (1047,6 × 1585,2 px en el SVG).
        var views = StudentTestSupport.CompleteGuide("estacion-meteorologica.json").Views;
        var (width, height) = Sheet(views);
        // Se compara el área: la guía ganó CE1 en el E01 y la hoja apaisada creció a lo ancho (45 × 35,3), pero ocupa la mitad.
        Assert.True(width * height < 43.6f * 66 * 0.6f && height < 66, $"la hoja mide {width} × {height}");
        Assert.True(width >= height, "la hoja sale apaisada, como la de Proteus");
        // Ningún cable ni tramo de etiqueta cruza otra red (la bandera G34 de AO bajaba hasta el cable de DO).
        Assert.Equal(0, SchematicMetrics.Wires(views.Circuit, views.Schematic).Crossings);
        // RH1 (la histéresis del KY-024, de DO al CURSOR) cuelga bajo M3 con sus dos cables, como la realimentación de un operacional: sin etiquetas M3.CURSOR.
        Assert.DoesNotContain(new SchematicNets(views.Circuit, views.Catalog).Flags(views.Schematic), f => f.Text.StartsWith("M3.", StringComparison.Ordinal));
        var (m3, rh1) = (views.Schematic.SymbolOf("M3")!, views.Schematic.SymbolOf("RH1")!);
        Assert.True(rh1.Position.Y > m3.Position.Y && MathF.Abs(rh1.Position.X - m3.Position.X) <= 2, $"RH1 en {rh1.Position}, M3 en {m3.Position}");
    }

    [Fact]
    public void A_two_pin_connector_hangs_under_the_nets_it_joins_and_no_wire_goes_round_it()
    {
        // J1 (la NTC) y J2 (la LDR) se enchufan entre dos redes: con las patas hacia arriba y debajo de ellas, los cables bajan a cada pata sin rodear la caja.
        var views = StudentTestSupport.CompleteGuide("estacion-meteorologica.json").Views;
        var nets = new SchematicNets(views.Circuit, views.Catalog);
        foreach (var reference in new[] { "J1", "J2" })
        {
            var symbol = views.Schematic.SymbolOf(reference)!;
            var shape = nets.Shape(symbol);
            Assert.All(shape.Pins, p => Assert.Equal(new Point2(0, -1), symbol.Turn(p.Direction)));
            var top = shape.Pins.Min(p => symbol.ToWorld(p.End).Y);
            foreach (var wire in views.Schematic.Wires.Where(w => views.Circuit.Wires.First(c => c.Id == w.WireId) is var c && (c.A.Component == reference || c.B.Component == reference)))
                Assert.All(wire.Points, p => Assert.True(p.Y <= top, $"{wire.WireId} baja por debajo de las patas de {reference}"));
            // El número más cercano a cada pata es el suyo (de lado, el «2» quedaba más cerca de la pata 1).
            var numbers = SchematicDrawing.Build(views.Circuit, views.Schematic, views.Catalog).OfType<DrawText>().Where(t => t.Owner == reference && t.Ink == Ink.PinLabel).ToList();
            foreach (var dot in SchematicDrawing.Build(views.Circuit, views.Schematic, views.Catalog).OfType<DrawDot>().Where(d => d.Owner == reference && d.Ink == Ink.Pin))
                Assert.Equal(dot.Pin, numbers.MinBy(t => MathF.Abs(t.At.X - dot.At.X) + MathF.Abs(t.At.Y - dot.At.Y))!.Text);
        }
    }

    [Fact]
    public void A_net_without_rail_or_micro_is_named_after_the_pin_of_its_biggest_part_not_a_number()
    {
        var (circuit, _, catalog) = Station();
        var nets = new SchematicNets(circuit, catalog);
        Assert.Equal("HALL.AO", nets.NameOf(nets.NetOf(new PinRef("HALL", "AO"))));
        Assert.DoesNotContain(nets.Nets, n => System.Text.RegularExpressions.Regex.IsMatch(nets.NameOf(n.Id), @"^N\d+$"));
    }
}
