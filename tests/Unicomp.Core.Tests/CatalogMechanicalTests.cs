// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;

namespace Unicomp.Core.Tests;

/// <summary>catalogo.json v3: el bloque mechanical con la masa de las piezas electrónicas (diseno-mecanica.md M0.4).</summary>
public class CatalogMechanicalTests
{
    private static ComponentCatalog Extract() => CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    /// <summary>Las piezas de la estación y de las monedas que están en el extracto llevan su masa con fuente.</summary>
    [Theory]
    [InlineData("ESP32_DevKit_38P", 15)]
    [InlineData("LM358", 0.44)]
    [InlineData("LM393", 0.44)]
    [InlineData("KY-024", 1)]
    [InlineData("Sonda_NTC_10k_B3950", 8)]
    [InlineData("Resistencia_1k", 0.19)]
    [InlineData("Ceramico_100nF", 0.16)]
    [InlineData("LED_3mm_Rojo", 0.14)]
    [InlineData("AHT20_BMP280", 4)]
    [InlineData("Iman_N50_5x3", 0.45)]
    [InlineData("Protoboard_830", 69)]
    [InlineData("FC-51", 3.4)]
    [InlineData("KY-003_A3144", 1)]
    [InlineData("TB6612FNG", 1.5)]
    [InlineData("Buck_XL4015", 16)]
    [InlineData("Fuente_12V_5A", 510)]
    public void Station_and_coin_parts_of_the_extract_carry_their_mass(string id, double grams)
    {
        var catalog = Extract();
        Assert.Equal(3, catalog.Version);
        var m = catalog.Get(id).Mechanical;
        Assert.NotNull(m);
        Assert.Equal(MechanicalKind.Body, m.Kind);
        Assert.Equal(grams, m.MassGrams);
        Assert.Contains("https://", m.MassSource, StringComparison.Ordinal);
        Assert.Equal((grams, false), catalog.Get(id).Mass());
    }

    [Fact]
    public void A_part_without_mass_is_estimated_from_its_box_at_1_5_g_per_cm3()
    {
        var catalog = Extract();
        var trimmer = catalog.Get("Trimmer_3296");
        Assert.Null(trimmer.Mechanical);
        var (grams, estimated) = trimmer.Mass();
        Assert.True(estimated);
        var s = trimmer.SizeMm!;
        Assert.Equal(s[0] * s[1] * s[2] * 1.5e-3, grams, 9);
        // Un catálogo v2 (sin bloque) carga igual.
        var old = new ComponentDefinition("X", "X", "basicos", "U", [], new(ElectricalModel.None), new(SymbolKind.Ic)) { SizeMm = [10, 10, 10] };
        Assert.Equal((1.5, true), old.Mass());
    }

    /// <summary>Como el exportador: la masa del extracto es la de build/electrico.json (las entradas que casan, la última gana).</summary>
    [Fact]
    public void The_extract_masses_match_electrico_json()
    {
        var electrico = JsonNode.Parse(File.ReadAllText(MechanicsLibraryTests.BuildFile("electrico.json")))!.AsObject();
        int compared = 0;
        foreach (var c in Extract().Components)
        {
            double? expected = null;
            foreach (var (key, entry) in electrico)
                if ((key == c.Id || key.StartsWith("re:", StringComparison.Ordinal) && Regex.IsMatch(c.Id, key[3..])) && entry is JsonObject o && o["massGrams"] is { } g)
                    expected = g.GetValue<double>();
            Assert.Equal(expected, c.Mechanical?.MassGrams);
            if (expected is not null) compared++;
        }
        Assert.True(compared >= 25, $"Solo {compared} masas comparadas.");
    }
}
