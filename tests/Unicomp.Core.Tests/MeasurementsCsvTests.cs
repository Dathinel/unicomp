using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class MeasurementsCsvTests
{
    [Fact]
    public void Write_Cabecera_Y_Columnas()
    {
        var noted = new NotedMeasurement(
            Terminal.Of(new PinRef("R1", "a")),
            Terminal.Of(new PinRef("R1", "b")),
            new Measurement(Volts: 4.98, Amps: null, Ohms: null),
            "caída en R1",
            new DateTime(2026, 1, 15, 10, 30, 0));

        string csv = MeasurementsCsv.Write([noted]);
        string[] lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Etiqueta;", lines[0]);
        string[] fields = lines[1].TrimEnd('\r').Split(';');
        Assert.Equal(7, fields.Length);
        Assert.Equal("caída en R1", fields[0]);
        Assert.Equal("4.98", fields[3]);
        Assert.Equal("2026-01-15 10:30:00", fields[6]);
    }

    [Fact]
    public void Write_Etiqueta_Con_Punto_Y_Coma_Se_Escapa()
    {
        var noted = new NotedMeasurement(
            Terminal.Of(new Hole("a", 1)),
            Terminal.Of(new Hole("j", 60)),
            new Measurement(Volts: 1.5, Amps: null, Ohms: null),
            "punto;medio");

        string csv = MeasurementsCsv.Write([noted]);
        Assert.Contains("\"punto;medio\"", csv);
    }
}
