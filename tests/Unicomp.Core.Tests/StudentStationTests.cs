// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;
using Xunit.Sdk;

namespace Unicomp.Core.Tests;

/// <summary>
/// El montaje de la estación meteorológica (un proyecto real: micro fuera de la protoboard, LM358 a caballo del canal, 12 resistencias
/// con sus patas a medida, sensores sueltos y módulos lejos unidos por cables largos, dos placas pegadas y un pin nombrado por su alias),
/// armado pieza a pieza como lo haría un estudiante, con las redes de su esquema como referencia y las piezas reales del catálogo:
/// NodeMCU-32S, KY-024, AHT20+BMP280, sonda NTC B3950 y LDR GL5528; los condensadores y las tiras de pines no están.
/// </summary>
public class StudentStationTests
{
    private static readonly ComponentCatalog Exported = StudentTestSupport.ExportedCatalog();
    private const string Esp = "NodeMCU_32S", Resistor = "Resistencia_330";

    // Pines del micro como los nombra el montaje; el 32 entra por su alias (GPIO32).
    private static readonly Dictionary<string, string> MicroPins = new(StringComparer.Ordinal)
    {
        ["5V"] = "5V", ["3V3"] = "3V3", ["GND"] = "GND", ["GND2"] = "GND_2", ["32"] = "GPIO32", ["33"] = "G33", ["35"] = "G35", ["34"] = "G34", ["27"] = "G27", ["21"] = "G21", ["22"] = "G22",
    };

    // Las redes del esquema de la estación (manual_armado/layout.js).
    private static readonly Dictionary<string, string[]> Nets = new(StringComparer.Ordinal)
    {
        ["5V"] = ["M1.5V", "U1.8"],
        ["3V3"] = ["M1.3V3", "RT2.2", "RM1.2", "RL2.2", "NTC1.1", "M3.+", "M2.VDD"],
        ["GND"] = ["M1.GND", "M1.GND_2", "U1.4", "RT1.2", "RT3.2", "RD2.2", "RL1.2", "RD4.2", "RM2.2", "M3.G", "M2.GND"],
        ["VNTC"] = ["U1.3", "RT1.1", "NTC1.2"],
        ["NA"] = ["U1.2", "RT2.1", "RT3.1", "RT4.2"],
        ["OUTA"] = ["U1.1", "RT4.1", "RD1.1"],
        ["T32"] = ["RD1.2", "RD2.1", "M1.G32"],
        ["L3V"] = ["RL2.1", "LDR1.1"],
        ["VLDR"] = ["U1.5", "RL1.1", "LDR1.2"],
        ["OUTB"] = ["U1.7", "U1.6", "RD3.1"],
        ["L33"] = ["RD3.2", "RD4.1", "M1.G33"],
        ["MON"] = ["RM1.1", "RM2.1", "M1.G35"],
        ["AO"] = ["M3.AO", "M1.G34"],
        ["DO"] = ["M3.DO", "M1.G27"],
        ["SDA"] = ["M2.SDA", "M1.G21"],
        ["SCL"] = ["M2.SCL", "M1.G22"],
    };

    private static PinRef P(string text) => new(text[..text.IndexOf('.', StringComparison.Ordinal)], text[(text.IndexOf('.', StringComparison.Ordinal) + 1)..]);

    private static Ray Down(float x, float z) => new(new System.Numerics.Vector3(x, 0.1f, z), new System.Numerics.Vector3(0, -1, 0));

    /// <summary>Hueco del manual de armado en las placas de Unicomp. El manual dibuja la fila a arriba y Unicomp abajo: las filas van en espejo (a ↔ j, T ↔ top, B ↔ bot) y las columnas igual; «T-11» es el hueco del riel sobre esa columna.</summary>
    private static Hole H(BoardSet boards, string text, int board = 0)
    {
        const string rows = "abcdefghij";
        if (text[0] is 'T' or 'B') return boards.NearestRailHole((text[0] == 'T' ? "top" : "bot") + text[1], int.Parse(text[2..], System.Globalization.CultureInfo.InvariantCulture), board);
        return new Hole(rows[9 - rows.IndexOf(text[0], StringComparison.Ordinal)].ToString(), int.Parse(text[1..], System.Globalization.CultureInfo.InvariantCulture), board);
    }

    private static Dictionary<string, Hole> PinHoles(CircuitViews views, string reference) =>
        AutoPlace3D.PinHoles(views.Layout.NewBoard(), views.Layout.PlacementOf(reference)!, views.Circuit, views.Catalog).ToDictionary(x => x.Pin, x => x.Hole);

    /// <summary>Arma la estación paso a paso; <paramref name="check"/> corre tras cada edición.</summary>
    private static EditorSession Build(Action<EditorSession> check)
    {
        var s = new EditorSession(Exported);
        void Done()
        {
            s.ViewsChanged();
            check(s);
        }

        // Dos protoboards pegadas por el lado largo: la 830 del circuito y una 400 para el monitor de 3V3.
        Assert.Equal(1, s.AddBoard(BreadboardKind.Points400));
        Done();

        // Paso 1: el micro, que no cabe con sitio para cablearlo, va fuera de la placa, a la izquierda (con el ratón).
        s.BeginPlace(Esp);
        s.MoveCursor(Down(-0.14f, 0));
        s.Click(Down(-0.14f, 0));
        Assert.True(s.Views.SetReference(s.Selected!, "M1"));
        Assert.Null(s.Views.Layout.PlacementOf("M1")!.Anchor);
        Done();

        // Paso 2: el LM358 a caballo del canal, pin 1 en la columna 28.
        Assert.Equal("U1", s.Views.AddComponent("LM358", anchor3D: H(s.Board, "f28")));
        var dip = PinHoles(s.Views, "U1");
        Assert.Equal((H(s.Board, "f28"), H(s.Board, "f31"), H(s.Board, "e31"), H(s.Board, "e28")), (dip["1"], dip["4"], dip["5"], dip["8"]));
        Assert.True(AutoPlace3D.CrossesChannel(dip.Values));
        Done();

        // Pasos 3 a 5: las doce resistencias, cada pata en su hueco (varias bajan a un riel).
        void Part(string name, double ohms, string from, string to, int board = 0)
        {
            var (a, b) = (H(s.Board, from, board), H(s.Board, to, board));
            var def = Exported.Get(Resistor);
            foreach (float rotation in new[] { 0f, 90, 180, 270 })
            {
                if (AutoPlace3D.LegSpanBetween(s.Board, def, a, b, rotation) is not { } span) continue;
                string r = s.Views.AddComponent(Resistor, anchor3D: a, rotation3D: rotation);
                s.Views.SetLegSpan(r, span);
                Assert.True(s.Views.SetValue(r, ohms));
                Assert.True(s.Views.SetReference(r, name));
                var holes = PinHoles(s.Views, name);
                Assert.Equal((a, b), (holes["1"], holes["2"]));
                Done();
                return;
            }
            throw new XunitException($"{name}: de {from} a {to} no hay un número entero de huecos.");
        }
        Part("RT4", 8200, "g28", "g29");
        Part("RT3", 20e3, "h29", "h31");
        Part("RT2", 30e3, "j29", "B+29");
        Part("RT1", 5600, "i30", "B-30");
        Part("RD1", 10e3, "h28", "h25");
        Part("RD2", 20e3, "j25", "B-25");
        Part("RL1", 4700, "b31", "T-31");
        Part("RL2", 910, "j43", "B+43");
        Part("RD3", 10e3, "c29", "c25");
        Part("RD4", 20e3, "a25", "T-25");
        Part("RM1", 10e3, "h16", "h12", board: 1);
        Part("RM2", 10e3, "i16", "i20", board: 1);
        Assert.Equal(12, s.Views.Circuit.Components.Count(c => Exported.Get(c.DefinitionId).Electrical.Model == ElectricalModel.Resistor));
        Assert.Equal(10e3, s.Views.Circuit.Component("RM1").Value ?? Exported.Get(s.Views.Circuit.Component("RM1").DefinitionId).Electrical.Value);

        // Paso 6: los sensores de dos patas, sueltos en la mesa aunque tengan huella, y los módulos sin huella, lejos (el mástil).
        void Loose(string name, string id, float x, float z, float rotation = 0)
        {
            s.BeginPlace(id);
            s.MoveCursor(Down(x, z));
            for (var i = 0; i < (int)(rotation / 15); i++) s.Rotate(15);
            s.Click(Down(x, z));
            Assert.Null(s.Notice);
            Assert.True(s.Views.SetReference(s.Selected!, name));
            Assert.Null(s.Views.Layout.PlacementOf(name)!.Anchor);
            Assert.Equal(rotation, s.Views.Layout.PlacementOf(name)!.RotationDegrees);
            Done();
        }
        Loose("NTC1", "Sonda_NTC_10k_B3950", 0.16f, -0.08f, 45);
        Loose("LDR1", "LDR_GL5528", 0.2f, -0.08f);
        Loose("M3", "KY-024", 0.34f, -0.3f, 30);
        Loose("M2", "AHT20_BMP280", 0.42f, -0.3f);

        // Los cables: de hueco a hueco, de la placa a un pin del micro o de un módulo, y de placa a placa.
        Terminal End(string text, int board)
        {
            if (!text.Contains(':', StringComparison.Ordinal)) return Terminal.Of(H(s.Board, text, board));
            var (part, pin) = (text[..text.IndexOf(':', StringComparison.Ordinal)], text[(text.IndexOf(':', StringComparison.Ordinal) + 1)..]);
            return Terminal.Of(new PinRef(part, part == "M1" ? MicroPins[pin] : pin));
        }
        void Cable(string color, string from, string to, int fromBoard = 0, int toBoard = 0)
        {
            s.Views.Connect3D(End(from, fromBoard), End(to, toBoard), color);
            Done();
        }
        Cable("rojo", "M1:5V", "T+1");
        Cable("negro", "M1:GND", "T-1");
        Cable("naranja", "M1:3V3", "B+1");
        Cable("negro", "M1:GND2", "B-1");
        // Las tierras del micro van unidas por dentro («bonds»); el puente entre los dos rieles de GND une además los de la placa.
        Cable("negro", "T-50", "B-50");
        Cable("rojo", "a28", "T+28");
        Cable("negro", "j31", "B-31");
        Cable("amarillo", "g25", "M1:32");
        Cable("verde", "d29", "d30");
        Cable("verde", "b25", "M1:33");
        Cable("naranja", "j12", "B+12", 1, 1);
        Cable("negro", "j20", "B-20", 1, 1);
        Cable("gris", "g16", "M1:35", 1);
        // De placa a placa: los rieles de 3V3 y de GND de la 830 alimentan los de la 400.
        Cable("naranja", "B+60", "B+2", 0, 1);
        Cable("negro", "B-60", "B-2", 0, 1);
        // Los cables del mástil: sonda, LDR y los dos módulos, de sus pines a la placa.
        Cable("naranja", "NTC1:1", "B+40");
        Cable("amarillo", "NTC1:2", "g30");
        Cable("verde", "LDR1:1", "g43");
        Cable("verde", "LDR1:2", "d31");
        Cable("naranja", "M3:+", "B+47");
        Cable("negro", "M3:G", "B-48");
        Cable("amarillo", "M3:AO", "M1:34");
        Cable("blanco", "M3:DO", "M1:27");
        Cable("naranja", "M2:VDD", "B+53");
        Cable("negro", "M2:GND", "B-54");
        Cable("azul", "M2:SDA", "M1:21");
        Cable("morado", "M2:SCL", "M1:22");
        return s;
    }

    private static void AssertNets(CircuitViews views)
    {
        var physical = AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog);
        var logical = CircuitAnalysis.Nodes(views.Circuit, views.Catalog);
        foreach (var (net, pins) in Nets)
        {
            Assert.All(pins.Skip(1), pin => Assert.True(physical.Connected(P(pins[0]), P(pin)), $"{net}: {pin} no está unido con {pins[0]} en el 3D"));
            Assert.All(pins.Skip(1), pin => Assert.True(logical.Node(P(pins[0])) == logical.Node(P(pin)), $"{net}: {pin} no está unido con {pins[0]} en el Circuit"));
        }
        // Ningún corto entre redes distintas.
        var first = Nets.ToDictionary(n => n.Key, n => P(n.Value[0]));
        foreach (var a in first)
            foreach (var b in first)
                if (string.CompareOrdinal(a.Key, b.Key) < 0) Assert.False(physical.Connected(a.Value, b.Value), $"corto entre {a.Key} y {b.Key}");
    }

    [Fact]
    public void The_weather_station_is_built_piece_by_piece_and_matches_its_schematic()
    {
        var s = Build(session => StudentTestSupport.AssertConsistent(session.Views));
        var views = s.Views;

        Assert.Equal(18, views.Circuit.Components.Count);
        Assert.Equal(27, views.Layout.Wires.Count);
        Assert.Empty(s.Unplaced);
        AssertNets(views);

        // El alias del pin vale como su nombre: el cable a «GPIO32» une M1.G32.
        Assert.Contains(views.Layout.Wires, w => w.B.Pin == new PinRef("M1", "GPIO32"));
        Assert.DoesNotContain(views.Circuit.Wires, w => w.A.Pin == "GPIO32" || w.B.Pin == "GPIO32");

        // Todo se pinta: cada cable tiene su ruta desde el pin real y ninguno se levanta más de lo que un cable de verdad.
        var loose = views.Layout.Placements.Where(p => p.Anchor is null).Select(p => p.Reference).Order().ToList();
        Assert.Equal(new[] { "LDR1", "M1", "M2", "M3", "NTC1" }, loose);
        foreach (var wire in views.Layout.Wires)
        {
            var route = AutoPlace3D.Route(wire, views.Circuit, views.Layout, views.Catalog);
            Assert.NotNull(route);
            foreach (var (terminal, end) in new[] { (wire.A, route.Start), (wire.B, route.End) })
                if (terminal.Pin is { } pin && views.Layout.PlacementOf(pin.Component) is { Anchor: null } placed)
                {
                    // Del pin real: de su punta o, si baja bajo el cuerpo, de donde asoma por arriba.
                    var def = views.Catalog.Get(views.Circuit.Component(pin.Component).DefinitionId);
                    var at = def.Pin(pin.Pin);
                    Assert.Equal(at.Direction.Y < -0.5f ? AutoPlace3D.LoosePinTop(placed, def, at) : AutoPlace3D.PinPosition(placed, at).Position, end);
                }
            Assert.InRange(Enumerable.Range(0, 65).Max(i => route.At(i / 64f).Y), 0, 0.08f);
        }
        var mast = AutoPlace3D.Route(views.Layout.Wires.Single(w => w.A.Pin == new PinRef("M2", "SDA")), views.Circuit, views.Layout, views.Catalog)!;
        Assert.True(mast.Length > 0.4f, "el cable del módulo del mástil es largo");
        Assert.Equal(18, s.Instances().Count());
        Assert.Equal(27, s.Wires().Count());
        Assert.Equal(18, s.ReferenceLabels().Count());
        Assert.NotEmpty(s.PinLabels());
        var bounds = s.SceneBounds();
        Assert.True(bounds.Max.X > 0.4f && bounds.Min.X < -0.14f);

        // Los avisos se calculan sobre el montaje entero sin fallar.
        s.Settle();
        Assert.DoesNotContain(s.Warnings, w => w.Code == "AVISOS_FALLO");
        using var live = s.Live;

        // Guardar y abrir lo deja igual.
        string json = AssemblyJson.Write(views.Assembly);
        using var file = new MemoryStream();
        s.Save(file, null);
        file.Position = 0;
        var back = new EditorSession(Exported);
        back.Load(file);
        using var backLive = back.Live;
        Assert.Equal(json, AssemblyJson.Write(back.Views.Assembly));
        AssertNets(back.Views);
        StudentTestSupport.AssertConsistent(back.Views);

        // Deshacer todo vuelve al montaje vacío de una placa, y rehacer, al de la estación.
        while (views.History.CanUndo) views.Undo();
        Assert.Empty(views.Circuit.Components);
        Assert.Single(views.Layout.Boards);
        while (views.History.CanRedo) views.Redo();
        // El último paso fue del 3D: el esquema traza sus cables pendientes al leerlo, como antes de deshacer.
        _ = views.Schematic;
        Assert.Equal(json, AssemblyJson.Write(views.Assembly));
    }

    [Fact]
    public void Rearranging_the_station_keeps_its_nets()
    {
        var s = Build(_ => { });
        var views = s.Views;
        void Done()
        {
            s.ViewsChanged();
            StudentTestSupport.AssertConsistent(views);
            AssertNets(views);
        }

        // El micro, a otro sitio de la mesa y girado: sus once cables salen de donde quedan los pines.
        Assert.True(s.BeginMove("M1"));
        s.MoveCursor(Down(-0.2f, 0.1f));
        s.Rotate();
        s.Rotate(15);
        s.Click(Down(-0.2f, 0.1f));
        Assert.Null(s.Notice);
        Assert.Equal(105, views.Layout.PlacementOf("M1")!.RotationDegrees);
        Done();

        // La segunda placa, despegada, girada y a la derecha: lo clavado en ella y sus cables van con ella.
        Assert.True(s.BeginMoveBoard(1));
        s.MoveCursor(Down(0.2f, 0.12f));
        s.Rotate();
        s.Click(Down(0.2f, 0.12f));
        Assert.Null(s.Notice);
        Assert.Equal(90, views.Layout.Boards[1].RotationDegrees);
        Assert.Equal(1, PinHoles(views, "RM1")["1"].Board);
        Done();

        // De vuelta junto a la primera se pega a ella.
        Assert.True(s.BeginMoveBoard(1));
        s.Rotate();
        s.Rotate();
        s.Rotate();
        s.MoveCursor(Down(0.003f, 0.0275f + 0.0275f + 0.006f));
        s.Click(Down(0.003f, 0.0275f + 0.0275f + 0.006f));
        Assert.Equal(new BoardPlacement(BreadboardKind.Points400, new Vector3(0, 0, 0.055f)), views.Layout.Boards[1]);
        Done();

        // Un módulo del mástil y un sensor, movidos y girados.
        Assert.True(s.BeginMove("M3"));
        s.MoveCursor(Down(0.1f, -0.35f));
        s.Click(Down(0.1f, -0.35f));
        s.SelectReference("NTC1");
        s.Rotate();
        Done();

        // RD3 es de las pocas con las dos patas solas en su tira: se mueve con sus cables sin soltar nada... salvo lo que comparte.
        s.SelectReference("RT4");
        Assert.True(s.BeginMove("RT4"));
        var away = StudentTestSupport.Over(s.Board, new Hole("d", 50));
        s.MoveCursor(away);
        s.Click(away);
        // RT4 compartía tira con U1.1/RD1.1 y con U1.2/RT2/RT3: al irse se suelta y se dice, sin llevarse nada ajeno.
        Assert.StartsWith("Al mover RT4 se soltaron las conexiones ", s.Notice, StringComparison.Ordinal);
        s.ViewsChanged();
        StudentTestSupport.AssertConsistent(views);
        Assert.False(AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog).Connected(P("RT4.1"), P("U1.1")));
        Assert.True(AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog).Connected(P("RD1.1"), P("U1.1")));
        s.Undo();
        Done();
    }

    [Theory]
    [InlineData(17)]
    [InlineData(241)]
    [InlineData(2026)]
    [InlineData(65537)]
    [InlineData(104729)]
    [InlineData(8675309)]
    [InlineData(777)]
    [InlineData(31337)]
    public void Random_edits_on_the_station_keep_both_views_consistent_and_the_history_exact(int seed)
    {
        // La estación recién abierta de su archivo: la historia empieza en ella.
        var built = Build(_ => { });
        using var builtLive = built.Live;
        var s = new EditorSession(Exported, AssemblyJson.Read(AssemblyJson.Write(built.Views.Assembly)));
        using var live = s.Live;
        var views = s.Views;
        var random = new Random(seed);
        _ = views.Schematic;
        string initial = AssemblyJson.Write(views.Assembly);
        var recent = new Queue<string>();
        var counts = new int[11];
        string[] rows = ["a", "b", "c", "d", "g", "h", "i", "j"];
        int step = 0;
        try
        {
            for (; step < 90; step++)
            {
                var components = views.Circuit.Components;
                string reference = components[random.Next(components.Count)].Reference;
                var boards = views.Layout.Boards;
                int board = random.Next(boards.Count);
                var hole = new Hole(rows[random.Next(rows.Length)], random.Next(1, s.Board.Boards[board].Columns + 1), board);
                (float x, float z) = (random.NextSingle() * 0.9f - 0.45f, random.NextSingle() * 0.7f - 0.4f);
                int operation = step < counts.Length ? step : random.Next(counts.Length);
                string beforeEdit = AssemblyJson.Write(views.Assembly);
                recent.Enqueue($"{step}: operación {operation}, {reference}, {hole}, ({x:0.000}, {z:0.000})");
                if (recent.Count > 8) recent.Dequeue();
                switch (operation)
                {
                    case 0: // pieza a un hueco con el ratón (si cabe)
                        s.BeginMove(reference);
                        s.MoveCursor(StudentTestSupport.Over(s.Board, hole));
                        s.Click(StudentTestSupport.Over(s.Board, hole));
                        s.Cancel();
                        break;
                    case 1: // pieza a la mesa con el ratón (si no pisa nada)
                        s.BeginMove(reference);
                        s.MoveCursor(Down(x, z));
                        s.Click(Down(x, z));
                        s.Cancel();
                        break;
                    case 2: // girar la seleccionada: un cuarto o el paso fino
                        s.SelectReference(reference);
                        s.Rotate(random.Next(2) == 0 ? 90 : 15);
                        break;
                    case 3: // llevar una placa a otro sitio, girándola a veces
                        s.BeginMoveBoard(board);
                        s.MoveCursor(Down(x, z));
                        if (random.Next(3) == 0) s.Rotate();
                        s.Click(Down(x, z));
                        s.Cancel();
                        break;
                    case 4: // cable de un hueco a otro de cualquier placa, o a un pin
                    {
                        var other = new Hole(rows[random.Next(rows.Length)], random.Next(1, s.Board.Boards[0].Columns + 1));
                        var def = Exported.Get(views.Circuit.Component(reference).DefinitionId);
                        var b = random.Next(2) == 0 ? Terminal.Of(other) : Terminal.Of(new PinRef(reference, def.Pins[random.Next(def.Pins.Count)].Name));
                        var a = Terminal.Of(hole);
                        var taken = AutoPlace3D.OccupiedHoles(views.Circuit, views.Layout, views.Catalog);
                        if (a != b && !taken.Contains(hole) && (b.Hole is not { } bh || !taken.Contains(bh))) views.Connect3D(a, b, "verde");
                        break;
                    }
                    case 5: // quitar un cable
                        if (views.Layout.Wires.Count > 0) views.Disconnect3D(views.Layout.Wires[random.Next(views.Layout.Wires.Count)].Id);
                        break;
                    case 6: // conexión desde el esquema, a veces por alias
                    {
                        var other = components[random.Next(components.Count)];
                        var (da, db) = (Exported.Get(views.Circuit.Component(reference).DefinitionId), Exported.Get(other.DefinitionId));
                        var a = new PinRef(reference, da.Pins[random.Next(da.Pins.Count)].Name);
                        var b = other.Reference == "M1" && random.Next(2) == 0 ? new PinRef("M1", "GND_38") : new PinRef(other.Reference, db.Pins[random.Next(db.Pins.Count)].Name);
                        if (a != b) views.Connect(a, b, "azul");
                        break;
                    }
                    case 7: // deshacer y a veces rehacer
                        s.Undo();
                        if (random.Next(2) == 0) s.Redo();
                        break;
                    case 8: // otra placa, o quitar la última si está vacía
                        if (boards.Count < 4 && random.Next(2) == 0) s.AddBoard(random.Next(2) == 0 ? BreadboardKind.Points400 : BreadboardKind.Points830);
                        else s.RemoveBoard(boards.Count - 1);
                        break;
                    case 9: // quitar una pieza (nunca el micro ni el operacional) o añadir una resistencia donde quepa
                        if (reference is not ("M1" or "U1") && random.Next(2) == 0) views.RemoveComponent(reference);
                        else views.AddComponent(Resistor);
                        break;
                    case 10: // separación de patas de una resistencia clavada
                        if (s.LegSpanOf(reference) is not null) s.SetLegSpan(reference, random.Next(1, 7));
                        break;
                }
                s.ViewsChanged();
                // Cuenta lo que de verdad cambió el montaje, no lo que solo se intentó.
                if (AssemblyJson.Write(views.Assembly) != beforeEdit) counts[operation]++;
                StudentTestSupport.AssertConsistent(views);
                // En la mesa nada queda encimado: ni una pieza suelta sobre una placa ni una placa sobre otra.
                foreach (var loose in views.Layout.Placements.Where(p => p.Anchor is null))
                    if (AutoPlace3D.FloorOf(Exported.Get(views.Circuit.Component(loose.Reference).DefinitionId), loose) is { } floor)
                        Assert.False(views.Layout.Boards.Any(b => floor.Overlaps(BoardSet.Floor(b))), $"{loose.Reference} quedó sobre una placa.");
                for (var i = 0; i < views.Layout.Boards.Count; i++)
                    for (var j = i + 1; j < views.Layout.Boards.Count; j++)
                        Assert.False(BoardSet.Overlap(views.Layout.Boards[i], views.Layout.Boards[j]), $"Las placas {i + 1} y {j + 1} se pisan.");
                _ = s.Instances().Count() + s.Wires().Count() + s.ReferenceLabels().Count() + s.PinLabels().Count();
            }
            Assert.True(counts.All(c => c > 0), $"Operaciones que no cambiaron nada: {string.Join(" ", counts)}.");

            string final = AssemblyJson.Write(views.Assembly);
            int undone = 0;
            for (; views.History.CanUndo; undone++) views.Undo();
            Assert.Equal(initial, AssemblyJson.Write(views.Assembly));
            AssertNets(views);
            // Solo lo deshecho aquí: un paso que la secuencia dejó deshecho no forma parte del final.
            for (; undone > 0; undone--) views.Redo();
            _ = views.Schematic;
            Assert.Equal(final, AssemblyJson.Write(views.Assembly));
        }
        catch (Exception ex)
        {
            string boards = string.Join(" ", views.Layout.Boards.Select(b => $"[{b.Kind} {b.Position} {b.RotationDegrees}]"));
            string pieces = string.Join(" ", views.Layout.Placements.Where(p => p.Anchor is not null).Select(p => $"{p.Reference}@{p.Anchor}/{p.RotationDegrees}/{views.Circuit.Component(p.Reference).LegSpan}:{string.Join(",", PinHoles(views, p.Reference).Values)}"));
            throw new XunitException($"Semilla {seed}, paso {step} ({string.Join("; ", recent)}) placas {boards} piezas {pieces} {ex}");
        }
    }
}
