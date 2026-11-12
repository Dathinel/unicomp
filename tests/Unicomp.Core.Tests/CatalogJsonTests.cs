using Unicomp.Core.Catalog;
using Unicomp.Core.Editor;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Simulation;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Contra un extracto real del catalogo.json que emite build/exportar-biblioteca.py (Datos/catalogo.json).</summary>
public class CatalogJsonTests
{
    private static readonly ComponentCatalog Catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    [Fact]
    public void Exporter_catalog_reads_geometry_and_electrical_model()
    {
        var led = Catalog.Get("LED_5mm_Rojo");
        Assert.Equal(("basicos/LED_5mm_Rojo.glb", "D", ElectricalModel.Led, 1.8, 0.02), (led.File, led.ReferencePrefix, led.Electrical.Model, led.Electrical.Value, led.Electrical.MaxCurrent));
        Assert.Equal((PinKind.Leg, PinRole.Anode), (led.Pin("A").Kind, led.Pin("A").Role));
        Assert.Equal([new("A", 0, 0), new("K", 1, 0)], led.Footprint!.Pins);
        Assert.Equal(330, Catalog.Get("Resistencia_330").Electrical.Value);
        Assert.Equal([["1", "3"], ["2", "4"]], Catalog.Get("Pulsador_6x6").Bonds);
        var esp = Catalog.Get("ESP32_DevKit_30P");
        Assert.Equal((PinRole.Bidirectional, 3.3), (esp.Pin("G2").Role, esp.Pin("G2").MaxVoltage));
        Assert.Equal((PinRole.PowerOut, 3.3), (esp.Pin("3V3").Role, esp.Pin("3V3").NominalVoltage));
        Assert.Equal(PinRole.Ground, esp.Pin("GND_14").Role);
        // El límite por pin es el recomendado (20 mA), no el máximo absoluto (40 mA), y la descripción lo dice.
        Assert.Equal(0.02, esp.Electrical.MaxCurrent);
        Assert.Contains("20 mA recomendados", esp.Description, StringComparison.Ordinal);
        var board = Catalog.Get("Protoboard_830");
        Assert.Equal(ElectricalModel.None, board.Electrical.Model);
        Assert.True(board.Properties!.Value.TryGetProperty("paso_mm", out _));
        Assert.True(board.Bytes > 0 && board.SizeMm!.Count == 3);
    }

    /// <summary>Cada pin de cada huella exportada cae en el hueco que declara: los machos a menos de 0,5 mm; las patas, que se doblan (pulsador 6x6, TO-92), a menos de un paso.</summary>
    [Fact]
    public void Exporter_footprints_put_every_pin_in_its_declared_hole()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        static int Row(Hole h) => Array.IndexOf(Breadboard.TerminalRows, h.Row);
        static Hole Declared(Hole anchor, FootprintPin p)
        {
            int r = Row(anchor) + p.RowOffset;
            return new(r >= 0 && r < 10 ? Breadboard.TerminalRows[r] : "?", anchor.Column + p.ColumnOffset);
        }
        var withFootprint = Catalog.Components.Where(c => c.Footprint is not null).ToList();
        Assert.Contains(withFootprint, c => c.Id == "ESP32_DevKit_30P");
        foreach (var def in withFootprint)
        {
            float MaxOff(Hole a)
            {
                var pl = AutoPlace3D.PlacementAt(board, def, "X", a, 0);
                return def.Footprint!.Pins.Max(p =>
                {
                    var expected = board.Position(Declared(a, p));
                    var actual = AutoPlace3D.PinPosition(pl, def.Pin(p.Pin)).Position;
                    return MathF.Max(MathF.Abs(actual.X - expected.X), MathF.Abs(actual.Z - expected.Z));
                });
            }
            // Varios anclajes pueden dejar todos los huecos "validos": el bueno es el que mejor cuadra las patas
            // (el Reparto_I2C monta a horcajadas del canal: la tira principal en b, A en e y B en f).
            var anchor = Breadboard.TerminalRows.SelectMany(r => Enumerable.Range(1, board.Columns).Select(c => new Hole(r, c)))
                .Where(a => def.Footprint!.Pins.All(p => board.IsValid(Declared(a, p))))
                .OrderBy(MaxOff)
                .First();
            var placement = AutoPlace3D.PlacementAt(board, def, "X", anchor, 0);
            var holes = AutoPlace3D.PinHoles(board, placement, def).ToDictionary(x => x.Pin, x => x.Hole);
            foreach (var p in def.Footprint!.Pins)
            {
                var pin = def.Pin(p.Pin);
                var expected = board.Position(Declared(anchor, p));
                var actual = AutoPlace3D.PinPosition(placement, pin).Position;
                float tolerance = pin.Kind == PinKind.Male ? 0.0005f : Breadboard.Pitch;
                float off = MathF.Max(MathF.Abs(actual.X - expected.X), MathF.Abs(actual.Z - expected.Z));
                Assert.True(off < tolerance, $"{def.Id}.{p.Pin} queda a {off * 1000:0.00} mm de {Declared(anchor, p)}");
                Assert.Equal(Declared(anchor, p), holes[p.Pin]);
            }
        }
        // El ESP32 de 30 pines ocupa 10 pasos entre filas (25,4 mm): de j a b, no de j a e.
        Assert.Equal(-8, Catalog.Get("ESP32_DevKit_30P").Footprint!.Pins.Single(p => p.Pin == "EN").RowOffset);
    }

    // Fallos 1 y 2 del repaso con ratón (docs/revision-raton-1-nov.md), regla provisional de diseno.md §6, pregunta 4.
    [Fact]
    public void Led_legs_sink_until_the_body_is_2_mm_over_the_surface()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        var led = Catalog.Get("LED_5mm_Rojo");  // sin asiento_mm: el asiento es el origen (base del aro), 27 mm sobre la punta del ánodo
        var placed = AutoPlace3D.PlacementAt(board, led, "LED1", new Hole("c", 10), 0);
        Assert.Equal(AutoPlace3D.BodyClearance, placed.Position.Y, 1e-6f);
        Assert.Equal(-0.025f, AutoPlace3D.PinPosition(placed, led.Pin("A")).Position.Y, 1e-6f);
        // Los rótulos de los pines no bajan con la pata: quedan en la superficie.
        var session = new EditorSession(Catalog);
        session.Views.Place3D(session.Views.AddComponent("LED_5mm_Rojo"), new Hole("c", 10));
        Assert.All(session.PinLabels(), l => Assert.Equal(0, l.Position.Y, 1e-6f));
    }

    [Fact]
    public void Resistor_seat_from_asiento_mm_is_2_mm_over_the_surface()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        var r = Catalog.Get("Resistencia_330");  // asiento_mm = 8: las puntas a 8 mm bajo el asiento
        var placed = AutoPlace3D.PlacementAt(board, r, "R1", new Hole("c", 10), 0);
        Assert.Equal(AutoPlace3D.BodyClearance, placed.Position.Y, 1e-6f);
        Assert.Equal(-0.006f, AutoPlace3D.PinPosition(placed, r.Pin("1")).Position.Y, 1e-6f);
    }

    [Fact]
    public void Module_with_side_header_rests_on_its_box()
    {
        var board = new Breadboard(BreadboardKind.Points830);
        var fc = Catalog.Get("FC-51");  // pines hacia +x: no se clava
        var placed = AutoPlace3D.PlacementAt(board, fc, "U1", new Hole("c", 10), 0);
        Assert.Equal(0, placed.Position.Y + fc.Bounds!.Value.Min.Y, 1e-6f);
        var gnd = AutoPlace3D.PinPosition(placed, fc.Pin("GND")).Position;
        var hole = board.Position(new Hole("c", 10));
        Assert.Equal(hole.X, gnd.X, 1e-6f);
        Assert.Equal(hole.Z, gnd.Z, 1e-6f);
        Assert.Equal(new Hole("c", 10), AutoPlace3D.PinHoles(board, placed, fc).Single(x => x.Pin == "GND").Hole);
    }

    /// <summary>Las 15 piezas del reparto de los behaviors exportan su etiqueta y, con los nombres de pin reales del
    /// catálogo, la fábrica de Simulation/Behaviors.cs crea su elemento (si un pin faltara, Create devuelve null).</summary>
    [Theory]
    [InlineData("LED_RGB_5mm", "rgb-led")]
    [InlineData("Display_7seg_5611", "seven-segment")]
    [InlineData("Regulador_7805", "ldo")]
    [InlineData("Buck_LM2596", "buck")]
    [InlineData("Buck_XL4015", "buck")]
    [InlineData("Buck_XL4016", "buck")]
    [InlineData("74HC14", "schmitt-inverter")]
    [InlineData("74HC86", "xor-gate")]
    [InlineData("PC817_x2", "optocoupler")]
    [InlineData("L298N", "hbridge")]
    [InlineData("L293D", "hbridge")]
    [InlineData("TB6612FNG", "hbridge")]
    [InlineData("NE555", "timer555")]
    [InlineData("LM358", "opamp")]
    [InlineData("MCP6002", "opamp")]
    public void Catalogo_exportado_lleva_los_behaviors_y_la_fabrica_los_despacha(string id, string behavior)
    {
        var def = Catalog.Get(id);
        Assert.Equal((ElectricalModel.Module, behavior), (def.Electrical.Model, def.Electrical.Behavior));
        Assert.NotNull(ModuleBehaviors.Create(def, name => { def.Pin(name); return 1; }, def.Electrical.Value));
    }

    [Fact]
    public void Exporter_catalog_feeds_the_simulator()
    {
        var c = new Circuit.Circuit();
        c.Components.Add(new("U1", "ESP32_DevKit_30P"));
        c.Components.Add(new("R1", "Resistencia_330"));
        c.Components.Add(new("D1", "LED_5mm_Rojo"));
        c.Components.Add(new("V1", "Fuente_12V_5A"));
        // D-003: el ESP32 solo da 3V3 con VIN alimentado.
        c.Connect(new("V1", "+V1"), new("U1", "VIN"));
        c.Connect(new("V1", "-V1"), new("U1", "GND"));
        c.Connect(new("U1", "3V3"), new("R1", "1"));
        c.Connect(new("R1", "2"), new("D1", "A"));
        c.Connect(new("D1", "K"), new("U1", "GND"));
        var s = CircuitAnalysis.Simulation(c, Catalog);
        s.Simulator.Step(1e-3);
        Assert.True(s.Simulator.Converged);
        Assert.InRange(s.Elements["D1"].Current, 4e-3, 5e-3);
        Assert.Empty(CircuitAnalysis.Warnings(c, Catalog));
    }
}
