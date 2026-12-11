// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Inspector.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Tests.Views;

/// <summary>Inspector (diseno.md §3.4): lo común de varias piezas, la edición directa por dígitos y los modelos intercambiables.</summary>
public sealed class InspectorFieldsTests
{
    [Fact]
    public void Common_value_or_dash_when_pieces_differ()
    {
        Assert.Equal("", InspectorFields.Common([]));
        Assert.Equal("4,7 kΩ", InspectorFields.Common(["4,7 kΩ"]));
        Assert.Equal("4,7 kΩ", InspectorFields.Common(["4,7 kΩ", "4,7 kΩ", "4,7 kΩ"]));
        Assert.Equal(InspectorFields.Mixed, InspectorFields.Common(["4,7 kΩ", "330 Ω"]));
        Assert.Equal("", InspectorFields.Common([null, ""]));
        Assert.Equal(InspectorFields.Mixed, InspectorFields.Common([null, "x"]));
    }

    [Fact]
    public void Digits_come_from_the_top_row_and_the_numeric_keypad()
    {
        Assert.Equal('0', InspectorFields.DigitOf(0x30));
        Assert.Equal('7', InspectorFields.DigitOf(0x37));
        Assert.Equal('9', InspectorFields.DigitOf(0x69));
        Assert.Null(InspectorFields.DigitOf(0x41));
        Assert.Null(InspectorFields.DigitOf(0x1B));
    }

    [Fact]
    public void Texts_describe_the_selection_and_the_wire_length()
    {
        Assert.Equal("R1", InspectorFields.Describe(["R1"]));
        Assert.Equal("3 piezas: R1, R2, LED1", InspectorFields.Describe(["R1", "R2", "LED1"]));
        Assert.Equal("4,2 cm", InspectorFields.Length(0.042f));
        Assert.Equal("8 mm", InspectorFields.Length(0.0081f));
    }

    [Fact]
    public void Models_share_prefix_electrical_model_and_pin_names()
    {
        var down = new Vector3(0, -1, 0);
        static PinDefinition Pin(string name, Vector3 dir) => new(name, PinKind.Leg, new Vector3(0, 0, 0), dir);
        var red = new ComponentDefinition("led_rojo", "LED rojo", "basicos", "LED", [Pin("A", down), Pin("K", down)], new(ElectricalModel.Led, 1.8), new(SymbolKind.Led));
        var green = new ComponentDefinition("led_verde", "LED verde", "basicos", "LED", [Pin("A", down), Pin("K", down)], new(ElectricalModel.Led, 2.1), new(SymbolKind.Led));
        var rgb = new ComponentDefinition("led_rgb", "LED RGB", "basicos", "LED", [Pin("R", down), Pin("G", down), Pin("B", down), Pin("K", down)], new(ElectricalModel.Led, 2), new(SymbolKind.Led));
        var resistor = new ComponentDefinition("r330", "Resistencia 330", "basicos", "R", [Pin("A", down), Pin("K", down)], new(ElectricalModel.Resistor, 330), new(SymbolKind.Resistor));
        var catalog = new ComponentCatalog(1, [rgb, resistor, green, red]);

        Assert.Equal(["led_rojo", "led_verde"], InspectorFields.Models(catalog, red).Select(m => m.Id));
        Assert.Equal(["led_rgb"], InspectorFields.Models(catalog, rgb).Select(m => m.Id));
        // La regla vive en Core (la misma que usa FindByValue); la App solo ordena por nombre.
        Assert.Equal(["led_verde", "led_rojo"], catalog.Compatible(red).Select(m => m.Id));
    }

    [Fact]
    public void Resistor_models_exclude_sensors_even_when_the_pins_and_nominal_value_match()
    {
        var resistor = new ComponentDefinition("Resistencia_330_vertical", "Resistencia 330 vertical", "basicos", "R",
            [new("1", PinKind.Leg, Vector3.Zero, new(0, -1, 0)), new("2", PinKind.Leg, Vector3.Zero, new(0, -1, 0))],
            new(ElectricalModel.Resistor, 330), new(SymbolKind.Resistor));
        var ldr = resistor with { Id = "LDR_GL5516", Name = "LDR GL5516", Electrical = new(ElectricalModel.Resistor, 10_000) };
        var ntc = ldr with { Id = "Termistor_NTC_MF52" };
        var fixed10k = ldr with { Id = "Resistencia_10k", Name = "Resistencia 10k" };
        var catalog = new ComponentCatalog(1, [ldr, ntc, resistor, fixed10k]);
        Assert.Equal(["Resistencia_10k", "Resistencia_330_vertical"], InspectorFields.Models(catalog, resistor).Select(d => d.Id));
        Assert.Equal(["LDR_GL5516"], InspectorFields.Models(catalog, ldr).Select(d => d.Id));
    }

    [Fact]
    public void Value_field_only_when_every_piece_has_a_value_of_the_same_magnitude()
    {
        var down = new Vector3(0, -1, 0);
        static PinDefinition Pin(string name, Vector3 dir) => new(name, PinKind.Leg, new Vector3(0, 0, 0), dir);
        var resistor = new ComponentDefinition("r330", "Resistencia 330", "basicos", "R", [Pin("1", down), Pin("2", down)], new(ElectricalModel.Resistor, 330), new(SymbolKind.Resistor));
        var pot = new ComponentDefinition("pot", "Potenciómetro", "basicos", "RV", [Pin("1", down), Pin("2", down), Pin("3", down)], new(ElectricalModel.Potentiometer, 10000), new(SymbolKind.Module));
        var capacitor = new ComponentDefinition("c100n", "Cerámico 100 nF", "basicos", "C", [Pin("1", down), Pin("2", down)], new(ElectricalModel.Capacitor, 100e-9), new(SymbolKind.Capacitor));
        var led = new ComponentDefinition("led", "LED", "basicos", "LED", [Pin("A", down), Pin("K", down)], new(ElectricalModel.Led, 1.8), new(SymbolKind.Led));

        Assert.True(InspectorFields.ShareMagnitude([resistor]));
        Assert.True(InspectorFields.ShareMagnitude([resistor, resistor, pot]));
        // Resistencia y condensador: «1k» sería 1 kΩ y 1 kF a la vez.
        Assert.False(InspectorFields.ShareMagnitude([resistor, capacitor]));
        Assert.False(InspectorFields.ShareMagnitude([resistor, led]));
        Assert.False(InspectorFields.ShareMagnitude([led]));
        Assert.False(InspectorFields.ShareMagnitude([]));
        Assert.Equal("Colocando R7: mueve el ratón sobre la protoboard, R gira, clic clava, Esc cancela.", InspectorFields.PlacingHint("R7"));
    }

    /// <summary>
    /// Modo caos, semilla 102 (paso 943): abrir un montaje con 2 MB de notas dejaba la interfaz más de 20 s poniéndolas en el cuadro
    /// del inspector. Unas notas así se enseñan con un aviso y sin editar (se conservan tal cual al guardar); las normales, enteras.
    /// </summary>
    [Fact]
    public void Las_notas_enormes_no_van_al_cuadro_de_texto()
    {
        var (shown, editable) = InspectorFields.NotesForBox(new string('ñ', 2_000_000));
        Assert.False(editable);
        Assert.True(shown.Length < 300, shown);
        Assert.Contains("2", shown, StringComparison.Ordinal);
        Assert.Equal(("Medí 3,3 V en el riel.", true), InspectorFields.NotesForBox("Medí 3,3 V en el riel."));
        Assert.True(InspectorFields.NotesForBox(new string('a', InspectorFields.MaxEditableNotes)).Editable);
    }
}
