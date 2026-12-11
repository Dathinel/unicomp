// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Guías versión 2: valor de la instancia, referencia de la guía al colocar, patas a medida, huecos en los Connect, emparejamiento sin cruces y lo que revisa el validador.</summary>
public class GuideV2Tests
{
    private static PinRef P(string reference, string pin) => new(reference, pin);

    [Fact]
    public void A_place_with_a_value_is_only_met_by_a_piece_of_that_value()
    {
        var guide = new Guide { Version = 2, Title = "Valor", Steps = [new(GuideStepKind.Place, "RT1 de 5,6 kΩ", "RT1", "resistencia_330", Value: 5600), new(GuideStepKind.Check, "Fin")] };
        var views = new CircuitViews(TestCatalog.Create());
        string r = views.AddComponent("resistencia_330", value: 10_000);
        var progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.False(progress.Done[0]);
        Assert.Contains($"Sobra {r} (", Assert.Single(progress.Extra), StringComparison.Ordinal);
        Assert.True(views.SetValue(r, 5600));
        Assert.True(GuideRunner.Evaluate(guide, views.Circuit, views.Catalog).Complete);
    }

    [Fact]
    public void Two_identical_pieces_are_paired_by_their_connections_without_a_false_extra_wire()
    {
        // La guía nombra primero la resistencia del ánodo; el alumno puso primero la del cátodo.
        var guide = new Guide
        {
            Version = 2,
            Title = "Dos iguales",
            Steps =
            [
                new(GuideStepKind.Place, "RA", "RA", "resistencia_330"), new(GuideStepKind.Place, "RB", "RB", "resistencia_330"),
                new(GuideStepKind.Place, "LED", "D1", "led_5mm_rojo"), new(GuideStepKind.Place, "Fuente", "V1", "fuente_dc"),
                new(GuideStepKind.Connect, "+ a RA", From: "V1.+", To: "RA.1"), new(GuideStepKind.Connect, "RA al ánodo", From: "RA.2", To: "D1.A"),
                new(GuideStepKind.Connect, "Cátodo a RB", From: "D1.K", To: "RB.2"), new(GuideStepKind.Connect, "RB a −", From: "RB.1", To: "V1.-"),
                new(GuideStepKind.Check, "Fin"),
            ],
        };
        var views = new CircuitViews(TestCatalog.Create());
        string onCathode = views.AddComponent("resistencia_330"), onAnode = views.AddComponent("resistencia_330");
        string d = views.AddComponent("led_5mm_rojo"), v = views.AddComponent("fuente_dc");
        views.Connect(P(v, "+"), P(onAnode, "1"));
        views.Connect(P(onAnode, "2"), P(d, "A"));
        views.Connect(P(d, "K"), P(onCathode, "2"));
        views.Connect(P(onCathode, "1"), P(v, "-"));
        var progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.Empty(progress.Extra);
        Assert.True(progress.Complete, string.Join("; ", progress.Missing));
        Assert.Equal((onAnode, onCathode), (progress.Mapping["RA"], progress.Mapping["RB"]));
    }

    [Fact]
    public void Colocar_leaves_the_guide_reference_value_and_leg_span()
    {
        var guide = new Guide
        {
            Version = 2,
            Title = "Colocar",
            Steps = [new(GuideStepKind.Place, "RT1 de c10 a c13", "RT1", "resistencia_330", "c10", Value: 5600, EndHole: "c13"), new(GuideStepKind.Check, "Fin")],
        };
        var session = new EditorSession(TestCatalog.Create());
        session.OpenGuide(guide);
        Assert.True(session.GuidePlace());
        var hole = session.Ghost!.Anchor!.Value;
        session.Click(StudentTestSupport.Over(session.Board, hole));
        var c = Assert.Single(session.Views.Circuit.Components);
        Assert.Equal(("RT1", 5600.0, 3), (c.Reference, c.Value!.Value, c.LegSpan!.Value));
        var holes = Layout3D.AutoPlace3D.PinHoles(session.Board, session.Views.Layout.PlacementOf("RT1")!, session.Views.Circuit, session.Views.Catalog).ToDictionary(x => x.Pin, x => x.Hole);
        Assert.Equal((new Hole("c", 10), new Hole("c", 13)), (holes["1"], holes["2"]));
        // Un solo paso de deshacer.
        session.Undo();
        Assert.Empty(session.Views.Circuit.Components);
    }

    [Fact]
    public void A_connect_to_a_hole_is_met_only_by_a_wire_that_reaches_that_hole()
    {
        var guide = new Guide
        {
            Version = 2,
            Title = "Hueco",
            Steps = [new(GuideStepKind.Place, "R1", "R1", "resistencia_330", "c10"), new(GuideStepKind.Connect, "R1.2 al riel", From: "R1.2", To: "top+3", Color: "rojo"), new(GuideStepKind.Check, "Fin")],
        };
        var views = new CircuitViews(TestCatalog.Create());
        string r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 10));
        Assert.False(GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout).Done[1]);
        views.Connect3D(Terminal.Of(P(r, "2")), Terminal.Of(new Hole("top-", 3)), "rojo");
        Assert.False(GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout).Done[1]);
        views.Connect3D(Terminal.Of(P(r, "2")), Terminal.Of(new Hole("top+", 8)), "rojo");
        var progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout);
        Assert.True(progress.Done[1]);
        Assert.Empty(progress.Extra);
        // Sin el 3D no hay forma de saber a qué hueco llega.
        Assert.False(GuideRunner.Evaluate(guide, views.Circuit, views.Catalog).Done[1]);
    }

    [Fact]
    public void A_later_set_of_the_same_kind_keeps_the_earlier_one_done()
    {
        var guide = new Guide
        {
            Version = 2,
            Title = "Ajustes",
            Steps = [new(GuideStepKind.Place, "Pot", "RV1", "potenciometro_10k"), new(GuideStepKind.Set, "Al 20 %", "RV1", Position: 0.2), new(GuideStepKind.Set, "Al 80 %", "RV1", Position: 0.8), new(GuideStepKind.Check, "Fin")],
        };
        var views = new CircuitViews(TestCatalog.Create());
        string rv = views.AddComponent("potenciometro_10k");
        // El del 20 % ya lo releva el del 80 %: lo vigila la medida que le siga.
        Assert.Equal([true, true, false, false], GuideRunner.Evaluate(guide, views.Circuit, views.Catalog).Done);
        views.SetPosition(rv, 0.8);
        Assert.True(GuideRunner.Evaluate(guide, views.Circuit, views.Catalog).Complete);
    }

    [Fact]
    public void The_validator_checks_the_version_2_fields()
    {
        const string json = """
            {
              "version": 2,
              "title": "Revisar v2",
              "steps": [
                { "stage": "Una", "kind": "Place", "text": "R", "reference": "R1", "definitionId": "resistencia_330", "suggestedHole": "c10", "endHole": "d14" },
                { "kind": "Place", "text": "R2", "reference": "R2", "definitionId": "resistencia_330", "suggestedHole": "c20", "table": [10, 20] },
                { "kind": "Set", "text": "Calor", "reference": "R1", "stimulus": 40 },
                { "kind": "Measure", "text": "Mide", "from": "R1.2", "to": "zz", "function": "VoltsDc", "expected": 1 },
                { "stage": "Dos", "kind": "Connect", "text": "Al riel", "from": "R1.2", "to": "top+99" },
                { "kind": "Check", "text": "Fin" }
              ]
            }
            """;
        var errors = GuideValidator.Validate(json, TestCatalog.Create()).Select(e => e.Message).ToList();
        Assert.Equal(
        [
            "paso 1: de c10 a d14 la otra pata de resistencia_330 no cae a un número entero de huecos en línea.",
            "paso 2: lleva hueco y sitio en la mesa: elige uno.",
            "paso 3: resistencia_330 no es un sensor: no tiene estímulo.",
            "paso 4: Hueco de guía mal escrito: «zz» (se esperaba c10 o top+5; en otra placa, 2:j30).",
            "paso 4: falta tolerance, mayor que 0.",
            "la etapa «Una» termina sin un paso Check.",
            "paso 5: el hueco top+99 no existe en la 830.",
        ], errors);

        // Lo de la versión 2 en una guía de la 1 se dice, no se ignora.
        var v1 = GuideJson.Write(new Guide { Title = "Vieja", Steps = [new(GuideStepKind.Info, "Suelda"), new(GuideStepKind.Check, "Fin")] });
        Assert.Equal("paso 1: usa campos de la versión 2: pon «version»: 2.", Assert.Single(GuideValidator.Validate(v1, TestCatalog.Create())).Message);
    }
}
