// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Bench.Logic;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Tests.Views;

/// <summary>Multímetro del banco: las seis funciones del selector, la pantalla, lo que se anota y los rótulos de las puntas.</summary>
public sealed class MultimeterReadoutTests
{
    [Fact]
    public void The_step_note_never_overwrites_what_the_student_wrote()
    {
        Assert.Equal("Mide RT1", MultimeterReadout.NoteText("", null, "Mide RT1"));
        Assert.Equal("Mide RT2", MultimeterReadout.NoteText("Mide RT1", "Mide RT1", "Mide RT2"));
        Assert.Equal("mi nota", MultimeterReadout.NoteText("mi nota", "Mide RT1", "Mide RT2"));
        Assert.Equal("", MultimeterReadout.NoteText("Mide RT1", "Mide RT1", null));
        Assert.Equal("mi nota", MultimeterReadout.NoteText("mi nota", "Mide RT1", null));
    }
    [Fact]
    public void The_selector_has_the_six_functions_in_order_with_their_symbols()
    {
        Assert.Equal(Enum.GetValues<MeterFunction>(), MultimeterReadout.Functions.Select(f => f.Function));
        Assert.Equal(["V⎓", "V~", "A", "Ω", "•))", "Hz"], MultimeterReadout.Functions.Select(f => f.Symbol));
        Assert.All(MultimeterReadout.Functions, f => Assert.False(string.IsNullOrWhiteSpace(f.Hint)));
        Assert.Equal("Frecuencia", MultimeterReadout.Name(MeterFunction.Frequency));
    }

    [Fact]
    public void The_display_says_why_there_is_no_reading()
    {
        Assert.Equal("—", MultimeterReadout.Display(null, probed: false));
        Assert.Equal("Sin red", MultimeterReadout.Display(null, probed: true));
        Assert.Equal("113,7 Hz", MultimeterReadout.Display(MeterReading.Of(MeterFunction.Frequency, 113.7, "Hz"), probed: true));
        Assert.Equal(LiveSimulation.DisconnectPower, MultimeterReadout.Display(new MeterReading(MeterFunction.Ohms, null, LiveSimulation.DisconnectPower), probed: true));
        Assert.Equal("Multímetro · 3,284 V", MultimeterReadout.Tab(MeterReading.Of(MeterFunction.VoltsDc, 3.284, "V")));
        Assert.Equal("Multímetro", MultimeterReadout.Tab(new MeterReading(MeterFunction.Ohms, null, "desconecta la alimentación")));
    }

    [Fact]
    public void What_gets_noted_keeps_volts_amps_and_ohms_in_their_columns()
    {
        Assert.Equal(new Measurement(4.98, null, null), MultimeterReadout.ToMeasurement(MeterReading.Of(MeterFunction.VoltsDc, 4.98, "V")));
        Assert.Equal(new Measurement(null, 0.0102, null), MultimeterReadout.ToMeasurement(MeterReading.Of(MeterFunction.Amps, 0.0102, "A")));
        Assert.Equal(new Measurement(null, null, 330), MultimeterReadout.ToMeasurement(MeterReading.Of(MeterFunction.Ohms, 330, "Ω")));
        Assert.Equal(new Measurement(null, null, null), MultimeterReadout.ToMeasurement(MeterReading.Of(MeterFunction.Frequency, 113.7, "Hz")));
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
        Assert.Equal("Anotada: 4,980 V (caída en R1) · 2 medidas anotadas", MultimeterReadout.Noted("4,980 V", " caída en R1 ", 2));
        Assert.Equal("Anotada: 113,7 Hz (DO), se esperaba 113,7 Hz · 1 medida anotada", MultimeterReadout.Noted("113,7 Hz", "DO", 1, "113,7 Hz"));
    }
}
