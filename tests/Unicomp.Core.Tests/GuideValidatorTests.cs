// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Guides;
using Unicomp.Core.Nets;

namespace Unicomp.Core.Tests;

/// <summary>Guía › Validar guía… (C2): cada fallo con la línea del JSON donde está y su motivo.</summary>
public class GuideValidatorTests
{
    private const string Broken = """
        {
          "title": "Rota a propósito",
          "steps": [
            { "kind": "Place", "text": "LED azul.", "reference": "D1", "definitionId": "led_5mm_azul" },
            { "kind": "Place", "text": "Resistencia fuera.", "reference": "R1", "definitionId": "resistencia_330", "suggestedHole": "c99" },
            { "kind": "Place", "text": "Fuente.", "reference": "V1", "definitionId": "fuente_dc" },
            { "kind": "Connect", "text": "Sin colocar.", "from": "R9.1", "to": "V1.+" },
            { "kind": "Connect", "text": "Pin inventado.", "from": "R1.2", "to": "V1.X" },
            { "kind": "Connect", "text": "Color raro.", "from": "R1.1", "to": "V1.-", "color": "fucsia" },
            { "kind": "Check", "text": "Fin." }
          ]
        }
        """;

    [Fact]
    public void Five_seeded_errors_come_out_with_their_line_and_reason()
    {
        var errors = GuideValidator.Validate(Broken, TestCatalog.Create());

        Assert.Equal(5, errors.Count);
        Assert.Equal((4, "paso 1: el componente «led_5mm_azul» no está en el catálogo."), (errors[0].Line, errors[0].Message));
        Assert.Equal((5, "paso 2: el hueco c99 no existe en la 830."), (errors[1].Line, errors[1].Message));
        Assert.Equal((7, "paso 4: R9 no se ha colocado en un paso anterior."), (errors[2].Line, errors[2].Message));
        Assert.Equal((8, "paso 5: fuente_dc no tiene el pin X."), (errors[3].Line, errors[3].Message));
        Assert.Equal(9, errors[4].Line);
        Assert.StartsWith("paso 6: el color «fucsia» no está en la paleta (rojo, negro", errors[4].Message, StringComparison.Ordinal);
        Assert.Equal("Línea 9: " + errors[4].Message, errors[4].ToString());
    }

    [Fact]
    public void Structure_errors_name_the_step_or_the_whole_guide()
    {
        var errors = GuideValidator.Validate("""
            {
              "steps": [
                { "kind": "Place", "text": "", "reference": "R1", "definitionId": "resistencia_330", "suggestedHole": "c61", "rotation": 45 },
                { "kind": "Place", "text": "Otra vez.", "reference": "R1", "definitionId": "resistencia_330" },
                { "kind": "Connect", "text": "Mal pin.", "from": "R1", "to": "R1.2" }
              ]
            }
            """, TestCatalog.Create());

        Assert.Equal(["La guía no tiene título.", "paso 1: sin texto.", "paso 1: rotation tiene que ser 0, 90, 180 o 270.", "paso 1: desde c61 la pata 2 de resistencia_330 queda fuera de la 830.", "paso 2: la referencia R1 ya se colocó en un paso anterior.", "paso 3: Pin de guía mal escrito: «R1» (se esperaba Referencia.Pin).", "paso 3: el último paso tiene que ser Check."], errors.Select(e => e.Message));
        Assert.Equal([1, 3, 3, 3, 4, 5, 5], errors.Select(e => e.Line));
        Assert.Equal("La guía no tiene pasos.", Assert.Single(GuideValidator.Validate("""{"title":"vacía","steps":[]}""", TestCatalog.Create())).Message);
        // La 400 tiene 30 columnas: c40 vale en la 830 y no en la 400.
        Assert.Empty(GuideValidator.Validate("""{"title":"ok","steps":[{"kind":"Place","text":"r","reference":"R1","definitionId":"resistencia_330","suggestedHole":"c40"},{"kind":"Check","text":"fin"}]}""", TestCatalog.Create()));
        Assert.Contains("c40 no existe en la 400", Assert.Single(GuideValidator.Validate("""{"title":"ok","steps":[{"kind":"Place","text":"r","reference":"R1","definitionId":"resistencia_330","suggestedHole":"c40"},{"kind":"Check","text":"fin"}]}""", TestCatalog.Create(), BreadboardKind.Points400)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Null_steps_and_null_step_elements_report_line_and_reason()
    {
        var nullSteps = Assert.Single(GuideValidator.Validate("""{"title":"x","steps":null}""", TestCatalog.Create()));
        Assert.Equal((1, "La guía no tiene pasos."), (nullSteps.Line, nullSteps.Message));

        var nullStep = Assert.Single(GuideValidator.Validate("""{"title":"x","steps":[null]}""", TestCatalog.Create()));
        Assert.Equal((1, "El paso 1 está vacío."), (nullStep.Line, nullStep.Message));

        var multiline = Assert.Single(GuideValidator.Validate("""
            {
              "title": "x",
              "steps": [
                null
              ]
            }
            """, TestCatalog.Create()));
        Assert.Equal((4, "El paso 1 está vacío."), (multiline.Line, multiline.Message));
    }

    [Fact]
    public void Malformed_json_reports_the_line_and_a_good_guide_reports_nothing()
    {
        var broken = Assert.Single(GuideValidator.Validate("{\n  \"title\": \"x\",\n  \"steps\": [ { \"kind\": \"Plaace\", \"text\": \"x\" } ]\n}", TestCatalog.Create()));
        Assert.Equal(3, broken.Line);
        Assert.StartsWith("JSON mal formado", broken.Message, StringComparison.Ordinal);
        Assert.Empty(GuideValidator.Validate("""
            {
              "title": "LED",
              "steps": [
                { "kind": "Place", "text": "LED.", "reference": "D1", "definitionId": "led_5mm_rojo", "suggestedHole": "c20" },
                { "kind": "Place", "text": "Fuente.", "reference": "V1", "definitionId": "fuente_dc" },
                { "kind": "Connect", "text": "Cable.", "from": "V1.+", "to": "D1.anodo", "color": "rojo" },
                { "kind": "Check", "text": "Fin." }
              ]
            }
            """, TestCatalog.Create()));
    }
}
