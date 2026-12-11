// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.App.Views.Catalog.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Geometry;

namespace Unicomp.App.Tests.Views;

/// <summary>Las secciones de diseno.md §3.1: «basicos» se parte por prefijo y el resto va 1:1.</summary>
public sealed class CatalogSectionsTests
{
    private static ComponentDefinition Def(string id, string category, string prefix, ElectricalModel model = ElectricalModel.None, double value = 0) =>
        new(id, id.Replace('_', ' '), category, prefix, [new("1", PinKind.Leg, Vector3.Zero, Vector3.Up, Role: PinRole.Anode), new("2", PinKind.Leg, Vector3.Zero, Vector3.Up)], new(model, value, 0, 0.02), new(SymbolKind.Ic));

    [Theory]
    [InlineData("Resistencia_330", "basicos", "R", "pasivos")]
    [InlineData("Ceramico_1nF", "basicos", "C", "pasivos")]
    [InlineData("LED_5mm_Rojo", "basicos", "D", "semiconductores")]
    [InlineData("Transistor_BC547", "basicos", "Q", "semiconductores")]
    [InlineData("Pulsador_6x6", "basicos", "S", "entrada")]
    [InlineData("Potenciometro_B10K", "basicos", "RV", "entrada")]
    [InlineData("Protoboard_830", "basicos", "BB", "protoboard")]
    [InlineData("Header_macho_1x40", "basicos", "J", "protoboard")]
    [InlineData("FC-51", "sensores", "U", "sensores")]
    [InlineData("ESP32_DevKit_30P", "micros", "U", "micros")]
    [InlineData("Chasis_carro", "mecanica/carro", "P", "mecanica")]
    [InlineData("Cojinete_608", "mecanica/linea_monedas", "P", "mecanica")]
    [InlineData("mi-pieza.pieza", "propios", "P", "propios")]
    public void Components_fall_in_their_section(string id, string category, string prefix, string section)
    {
        Assert.Equal(section, CatalogSections.KeyOf(Def(id, category, prefix)));
        Assert.Contains(CatalogSections.All, s => s.Key == section);
    }

    [Fact]
    public void Sections_keep_the_fixed_order_with_favorites_and_recent_first()
    {
        Assert.Equal(["favoritos", "recientes", "propios", "pasivos", "semiconductores", "entrada", "protoboard", "sensores", "alimentacion", "actuadores", "drivers", "modulos", "micros", "mecanica"], CatalogSections.All.Select(s => s.Key));
        Assert.Equal("Mis piezas", CatalogSections.All.Single(s => s.Key == "propios").Title);
        Assert.Equal("catalogo.pasivos", CatalogSections.SettingKey("pasivos"));
    }

    [Fact]
    public void Initials_and_texts_come_from_the_definition()
    {
        var led = Def("LED_5mm_Rojo", "basicos", "D", ElectricalModel.Led, 1.8);
        Assert.Equal("L5", CatalogSections.Initials(led));
        Assert.Equal("F5", CatalogSections.Initials(Def("FC-51", "sensores", "U")));
        Assert.Equal("LED 5mm Rojo\nPines: 1 (ánodo) · 2", CatalogTexts.Tooltip(led));
        Assert.Equal("máx. 20 mA", CatalogTexts.Limits(led.Electrical));
        Assert.Equal("330 Ω", CatalogTexts.Value(Def("Resistencia_330", "basicos", "R", ElectricalModel.Resistor, 330)));
    }
}
