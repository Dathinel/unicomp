// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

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
        Assert.Equal(10, fields.Length);
        Assert.Equal("caída en R1", fields[0]);
        Assert.Equal("4.98", fields[3]);
        Assert.Equal("2026-01-15 10:30:00", fields[6]);
        Assert.Equal("V⎓", fields[7]);
        Assert.Equal("4,98 V", fields[8]);
        Assert.Equal("", fields[9]);
    }

    [Fact]
    public void Write_Columnas_De_Antes_Iguales_Y_Funcion_Mostrado_Esperado_Al_Final()
    {
        var noted = new NotedMeasurement(
            Terminal.Of(new PinRef("U1", "OUT")),
            Terminal.Of(new PinRef("U1", "GND")),
            new Measurement(Volts: null, Amps: null, Ohms: null),
            "salida",
            new DateTime(2026, 1, 15, 10, 30, 0),
            "113,7 Hz",
            "100 Hz",
            MeterFunction.Frequency);

        string[] lines = MeasurementsCsv.Write([noted]).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string[] header = lines[0].TrimEnd('\r').Split(';');
        string[] fields = lines[1].TrimEnd('\r').Split(';');

        Assert.Equal(["Etiqueta", "Punta +", "Punta -", "Voltios", "Amperios", "Ohmios", "Hora", "Función", "Mostrado", "Esperado"], header);
        Assert.Equal(["salida", "U1.OUT", "U1.GND", "", "", "", "2026-01-15 10:30:00", "Hz", "113,7 Hz", "100 Hz"], fields);
    }

    [Theory]
    [InlineData("113,7 Hz", "Hz")]
    [InlineData("1,414 V", "V~")]
    [InlineData("12,30 mV", "V~")]
    [InlineData("0,000 Ω", "•))")]
    [InlineData("—", "")]
    public void Write_Medida_Antigua_Sin_Magnitud_Deduce_La_Funcion_De_Lo_Mostrado(string shown, string function)
    {
        // Antes de guardar la función, V~, Hz y continuidad se anotaban solo con la pantalla.
        var old = new NotedMeasurement(Terminal.Of(new Hole("a", 1)), Terminal.Of(new Hole("a", 2)), new Measurement(null, null, null), "", null, shown);

        string[] fields = MeasurementsCsv.Write([old]).Split('\n', StringSplitOptions.RemoveEmptyEntries)[1].TrimEnd('\r').Split(';');

        Assert.Equal(function, fields[7]);
        Assert.Equal(shown, fields[8]);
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
