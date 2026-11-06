using Unicomp.App.Views.Bench.Logic;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Tests.Views;

/// <summary>Multímetro del banco (diseno.md §3.7): el selector V/A/Ω recorta la lectura y lo anotado; rótulos de las puntas.</summary>
public sealed class MultimeterReadoutTests
{
    private static readonly Measurement Full = new(4.98, 0.0102, 330);

    [Theory]
    [InlineData(MeterMode.Volts, "4,98 V")]
    [InlineData(MeterMode.Amps, "10,20 mA")]
    [InlineData(MeterMode.Ohms, "330,00 Ω")]
    public void The_readout_shows_only_the_selected_quantity(MeterMode mode, string expected) => Assert.Equal(expected, MultimeterReadout.Text(Full, mode, running: false));

    [Fact]
    public void Missing_quantities_say_why()
    {
        Assert.Equal("—", MultimeterReadout.Text(null, MeterMode.Volts, running: false));
        Assert.Equal("—", MultimeterReadout.Text(new Measurement(4.98, null, null), MeterMode.Amps, running: true));
        Assert.Equal("varias ramas", MultimeterReadout.Text(new Measurement(4.98, null, null, SeveralBranches: true), MeterMode.Amps, running: true));
        Assert.Equal("Ω: pausa la simulación", MultimeterReadout.Text(new Measurement(4.98, 0.01, null), MeterMode.Ohms, running: true));
        Assert.Equal("—", MultimeterReadout.Text(new Measurement(4.98, 0.01, null), MeterMode.Ohms, running: false));
        Assert.Equal("∞ Ω", MultimeterReadout.Text(new Measurement(null, null, double.PositiveInfinity), MeterMode.Ohms, running: false));
    }

    [Fact]
    public void What_gets_noted_is_only_the_selected_quantity()
    {
        Assert.Equal(new Measurement(4.98, null, null), MultimeterReadout.Select(Full, MeterMode.Volts));
        Assert.Equal(new Measurement(null, 0.0102, null), MultimeterReadout.Select(Full, MeterMode.Amps));
        Assert.Equal(new Measurement(null, null, 330), MultimeterReadout.Select(Full, MeterMode.Ohms));
        Assert.True(MultimeterReadout.Select(new Measurement(1, null, null, SeveralBranches: true), MeterMode.Amps).SeveralBranches);
    }

    [Fact]
    public void Probe_labels_and_counts_read_in_spanish()
    {
        Assert.Equal("+ R1.1", MultimeterReadout.Probe("+", Terminal.Of(new PinRef("R1", "1"))));
        Assert.Equal("− Fila c · columna 12", MultimeterReadout.Probe("−", Terminal.Of(new Hole("c", 12))));
        Assert.Equal("+ —", MultimeterReadout.Probe("+", null));
        Assert.Equal("Sin medidas anotadas", MultimeterReadout.Count(0));
        Assert.Equal("1 medida anotada", MultimeterReadout.Count(1));
        Assert.Equal("3 medidas anotadas", MultimeterReadout.Count(3));
        Assert.Equal("Anotada: 4,98 V (caída en R1) · 2 medidas anotadas", MultimeterReadout.Noted(new Measurement(4.98, null, null), " caída en R1 ", 2));
        Assert.Equal("Anotada: 10,20 mA · 1 medida anotada", MultimeterReadout.Noted(new Measurement(null, 0.0102, null), "", 1));
    }
}
