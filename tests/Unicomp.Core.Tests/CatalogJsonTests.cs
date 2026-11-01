using Unicomp.Core.Catalog;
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
        var board = Catalog.Get("Protoboard_830");
        Assert.Equal(ElectricalModel.None, board.Electrical.Model);
        Assert.True(board.Properties!.Value.TryGetProperty("paso_mm", out _));
        Assert.True(board.Bytes > 0 && board.SizeMm!.Count == 3);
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
