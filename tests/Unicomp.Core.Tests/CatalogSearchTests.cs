// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;

namespace Unicomp.Core.Tests;

/// <summary>Búsqueda de diseno.md §3.1 contra el extracto real del exportador (Datos/catalogo.json, con los alias de build/electrico.json) y el catálogo de pruebas.</summary>
public class CatalogSearchTests
{
    private static readonly ComponentCatalog Exported = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    private static string[] Ids(ComponentCatalog catalog, string query) => CatalogSearch.Filter(catalog.Components, query).Select(c => c.Id).Order(StringComparer.Ordinal).ToArray();

    // Las diez consultas del «Terminado» de B1 (y las que la tabla de sinónimos y los alias prometen).
    [Theory]
    [InlineData("led", "LED_3mm_Rojo;LED_5mm_Rojo;LED_RGB_5mm;OLED_0.96_SSD1306")]
    [InlineData("resistor", "LDR_GL5516;LDR_GL5528;Resistencia_100;Resistencia_10k;Resistencia_1M;Resistencia_1k;Resistencia_330;Resistencia_4k7;Resistencia_metalica_1pct;Sonda_NTC_10k_B3950;Termistor_NTC_MF52")]
    [InlineData("R", "LDR_GL5516;LDR_GL5528;Resistencia_100;Resistencia_10k;Resistencia_1M;Resistencia_1k;Resistencia_330;Resistencia_4k7;Resistencia_metalica_1pct;Sonda_NTC_10k_B3950;Termistor_NTC_MF52")]
    [InlineData("330", "Resistencia_330")]
    [InlineData("pulsador", "Pulsador_6x6")]
    [InlineData("Botón", "Pulsador_6x6")]
    [InlineData("switch", "Pulsador_6x6")]
    [InlineData("infrarrojo", "FC-51")]
    [InlineData("micro", "ESP32_DevKit_30P;ESP32_DevKit_38P;NodeMCU_32S")]
    [InlineData("12", "Fuente_12V_5A;TB6612FNG")]
    [InlineData("breadboard", "Protoboard_830")]
    [InlineData("esp32 micro", "ESP32_DevKit_30P;ESP32_DevKit_38P;NodeMCU_32S")]
    [InlineData("sensores", "AHT20_BMP280;DS3231;FC-51;Iman_N50_5x3;KY-003_A3144;KY-024;Mastil_estacion;Rotor_anemometro;Sonda_NTC_10k_B3950")]
    [InlineData("anemómetro", "KY-024;Rotor_anemometro")]
    [InlineData("comparador", "KY-024;LM393")]
    [InlineData("rojo led", "LED_3mm_Rojo;LED_5mm_Rojo")]
    [InlineData("xyz", "")]
    public void Queries_return_the_expected_component(string query, string expected) =>
        Assert.Equal(expected.Split(';', StringSplitOptions.RemoveEmptyEntries), Ids(Exported, query));

    // «49» está dentro del alias «49E» y del id «SS49E»: dos caracteres con cifra buscan en el texto, no solo por prefijo de palabra.
    [Theory]
    [InlineData("49")]
    [InlineData("SS49")]
    [InlineData("hall")]
    public void The_SS49E_is_found_by_digits_inside_its_name(string query)
    {
        var f4 = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo-f4.json"));
        Assert.Contains("SS49E", Ids(f4, query));
    }

    [Fact]
    public void Empty_query_returns_everything() => Assert.Equal(Exported.Components.Count, Ids(Exported, "  ").Length);

    [Fact]
    public void Exporter_writes_the_aliases_of_electrico_json()
    {
        Assert.Contains("infrarrojo", Exported.Get("FC-51").Aliases!);
        Assert.Contains("botón", Exported.Get("Pulsador_6x6").Aliases!);
        Assert.Null(Exported.Get("Resistencia_330").Aliases);
    }

    [Fact]
    public void A_value_with_suffix_filters_by_factory_value_and_short_words_only_by_prefix()
    {
        var catalog = TestCatalog.Create();
        Assert.Equal(["potenciometro_10k"], Ids(catalog, "10k"));
        Assert.Equal(["resistencia_330"], Ids(catalog, "330"));
        Assert.Equal(["led_5mm_rojo"], Ids(catalog, "LED"));
        Assert.Equal(["resistencia_330"], Ids(catalog, "r"));
        Assert.Empty(Ids(catalog, "c"));
        Assert.Equal(["fuente_dc"], Ids(catalog, "5"));
    }

    [Fact]
    public void Normalize_drops_accents_and_case() => Assert.Equal("boton ceramico", CatalogSearch.Normalize("Botón Cerámico"));
}
