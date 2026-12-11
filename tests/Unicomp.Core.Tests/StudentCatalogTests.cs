// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.RegularExpressions;
using Unicomp.Core.Catalog;

namespace Unicomp.Core.Tests;

public class StudentCatalogTests
{
    public static IEnumerable<object[]> ComponentCases()
    {
        foreach (var (name, catalog) in new[] { ("pruebas", TestCatalog.Create()), ("exportado", StudentTestSupport.ExportedCatalog()) })
            foreach (var component in catalog.Components) yield return [name, component.Id];
    }

    [Theory]
    [MemberData(nameof(ComponentCases))]
    public void Every_catalog_entry_has_unique_pins_valid_roles_and_finite_limits(string source, string id)
    {
        var catalog = source == "pruebas" ? TestCatalog.Create() : StudentTestSupport.ExportedCatalog();
        var definition = CatalogJson.Read(CatalogJson.Write(catalog)).Get(id);
        Assert.False(string.IsNullOrWhiteSpace(definition.Name));
        Assert.False(string.IsNullOrWhiteSpace(definition.ReferencePrefix));
        Assert.Equal(definition.Pins.Count, definition.Pins.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.All(definition.Pins, pin =>
        {
            Assert.False(string.IsNullOrWhiteSpace(pin.Name));
            Assert.True(float.IsFinite(pin.Position.X) && float.IsFinite(pin.Position.Y) && float.IsFinite(pin.Position.Z));
            Assert.True(float.IsFinite(pin.Direction.X) && float.IsFinite(pin.Direction.Y) && float.IsFinite(pin.Direction.Z));
            if (pin.MaxVoltage is { } maximum) Assert.True(double.IsFinite(maximum) && maximum > 0);
            if (pin.NominalVoltage is { } nominal) Assert.True(double.IsFinite(nominal) && nominal >= 0);
            foreach (string alias in pin.Aliases ?? []) Assert.Same(pin, definition.Pin(alias));
        });
        var electrical = definition.Electrical;
        Assert.True(double.IsFinite(electrical.Value));
        Assert.True(double.IsFinite(electrical.MaxVoltage) && electrical.MaxVoltage >= 0);
        Assert.True(double.IsFinite(electrical.MaxCurrent) && electrical.MaxCurrent >= 0);
        if (electrical.Model is ElectricalModel.Resistor or ElectricalModel.Capacitor or ElectricalModel.Inductor or ElectricalModel.Potentiometer or ElectricalModel.Led)
            Assert.True(electrical.Value > 0, $"{id}: valor {electrical.Value}.");
        if (electrical.Model == ElectricalModel.Led)
        {
            Assert.Single(definition.Pins, p => p.Role == PinRole.Anode);
            Assert.Single(definition.Pins, p => p.Role == PinRole.Cathode);
            Assert.True(electrical.MaxCurrent > 0);
        }
        if (electrical.Model == ElectricalModel.Supply)
        {
            Assert.Contains(definition.Pins, p => p.Role == PinRole.PowerOut);
            Assert.Contains(definition.Pins, p => p.Role == PinRole.Ground);
        }
        if (definition.Footprint is { } footprint)
        {
            Assert.True(float.IsFinite(footprint.PitchMeters) && footprint.PitchMeters > 0);
            Assert.Equal(footprint.Pins.Count, footprint.Pins.Select(p => p.Pin).Distinct(StringComparer.Ordinal).Count());
            Assert.All(footprint.Pins, pin => Assert.Contains(definition.Pins, p => p.Name == pin.Pin));
        }
        foreach (var bond in definition.Bonds ?? [])
        {
            Assert.Equal(bond.Count, bond.Distinct(StringComparer.Ordinal).Count());
            Assert.All(bond, name => Assert.Contains(definition.Pins, pin => pin.Name == name));
        }
    }

    [Fact]
    public void Electrical_overlay_rules_have_valid_models_roles_patterns_and_positive_explicit_limits()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(StudentTestSupport.Root, "build", "electrico.json")));
        foreach (var rule in document.RootElement.EnumerateObject().Where(p => p.Name != "_"))
        {
            if (rule.Name.StartsWith("re:", StringComparison.Ordinal)) Assert.NotNull(new Regex(rule.Name[3..], RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
            if (rule.Value.TryGetProperty("model", out var model)) Assert.True(Enum.TryParse<ElectricalModel>(model.GetString(), out _), rule.Name);
            foreach (string key in new[] { "value", "maxCurrent", "maxVoltage" })
                if (rule.Value.TryGetProperty(key, out var value)) Assert.True(double.IsFinite(value.GetDouble()) && value.GetDouble() > 0, $"{rule.Name}.{key}");
            if (!rule.Value.TryGetProperty("pins", out var pins)) continue;
            foreach (var pin in pins.EnumerateObject())
            {
                if (pin.Name.StartsWith("re:", StringComparison.Ordinal)) Assert.NotNull(new Regex(pin.Name[3..], RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
                if (pin.Value.TryGetProperty("role", out var role)) Assert.True(Enum.TryParse<PinRole>(role.GetString(), out _), $"{rule.Name}.{pin.Name}");
                // null en un pin borra el límite heredado de una regla anterior (la pila de 9 V frente al VCC de "*").
                foreach (string key in new[] { "maxVoltage", "nominalVoltage" })
                    if (pin.Value.TryGetProperty(key, out var value) && value.ValueKind != JsonValueKind.Null) Assert.True(double.IsFinite(value.GetDouble()) && value.GetDouble() > 0, $"{rule.Name}.{pin.Name}.{key}");
            }
        }
    }

    [Theory]
    [InlineData("ELECTRÓNICA", "electrónica")]
    [InlineData("OPTOELECTRONICA", "optoelectrónica")]
    [InlineData("POTENCIÓMETRO", "potenciometro")]
    [InlineData("ALIMENTACIÓN", "alimentacion")]
    [InlineData("OBSTÁCULOS", "obstaculos")]
    [InlineData("BOTo\u0301N", "botón")]
    public void Search_has_identical_results_for_case_accents_and_decomposed_unicode(string query, string plain)
    {
        var catalog = new ComponentCatalog(1, [.. TestCatalog.Create().Components, .. StudentTestSupport.ExportedCatalog().Components]);
        var expected = CatalogSearch.Filter(catalog.Components, plain).Select(c => c.Id).Order().ToArray();
        Assert.NotEmpty(expected);
        Assert.Equal(expected, CatalogSearch.Filter(catalog.Components, query).Select(c => c.Id).Order());
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(329)]
    [InlineData(329.999)]
    [InlineData(330.001)]
    [InlineData(331)]
    [InlineData(999)]
    [InlineData(999.99)]
    [InlineData(1000.01)]
    [InlineData(1001)]
    [InlineData(1e12)]
    public void FindByValue_returns_null_outside_the_exact_match_tolerance(double value)
    {
        var original = TestCatalog.Create().Get("resistencia_330");
        var low = original with { Id = "resistencia_low" };
        var high = original with { Id = "resistencia_high", Electrical = new(ElectricalModel.Resistor, 1000) };
        var catalog = new ComponentCatalog(1, [low, high]);
        // Una pieza modelada solo sustituye si su valor coincide (a una millonésima). Con «el más cercano», teclear 329 Ω cambiaría
        // la pieza por la de 330 Ω y se perdería el valor del alumno: con null, SetValue y «Arreglar» dejan la pieza con valor propio.
        Assert.Null(catalog.FindByValue(low, value));
        Assert.Null(catalog.FindByValue(high, value));
    }

    [Theory]
    [InlineData(329.9998, "resistencia_low")]
    [InlineData(330.0002, "resistencia_low")]
    [InlineData(999.9995, "resistencia_high")]
    [InlineData(1000.0005, "resistencia_high")]
    public void FindByValue_accepts_rounding_inside_its_relative_tolerance(double value, string expected)
    {
        var original = TestCatalog.Create().Get("resistencia_330");
        var low = original with { Id = "resistencia_low" };
        var high = original with { Id = "resistencia_high", Electrical = new(ElectricalModel.Resistor, 1000) };
        Assert.Equal(expected, new ComponentCatalog(1, [low, high]).FindByValue(low, value)?.Id);
    }
}
