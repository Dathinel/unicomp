// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

public class GuideTests
{
    private static PinRef P(string reference, string pin) => new(reference, pin);

    private static Guide LedWithButton() => GuideJson.Read("""
        {
          "title": "LED con pulsador",
          "steps": [
            { "kind": "Place", "text": "Coloca el pulsador.", "reference": "S1", "definitionId": "pulsador_6x6", "suggestedHole": "j10" },
            { "kind": "Place", "text": "Coloca la resistencia.", "reference": "R1", "definitionId": "resistencia_330", "suggestedHole": "c20" },
            { "kind": "Place", "text": "Coloca el LED.", "reference": "D1", "definitionId": "led_5mm_rojo", "suggestedHole": "c30" },
            { "kind": "Place", "text": "Pon la fuente.", "reference": "V1", "definitionId": "fuente_dc" },
            { "kind": "Connect", "text": "+ a la pata 1 del pulsador.", "from": "V1.+", "to": "S1.1", "color": "rojo" },
            { "kind": "Connect", "text": "Pata 2 del pulsador a la resistencia.", "from": "S1.2", "to": "R1.1" },
            { "kind": "Connect", "text": "Resistencia al ánodo.", "from": "R1.2", "to": "D1.A" },
            { "kind": "Connect", "text": "Cátodo a -.", "from": "D1.K", "to": "V1.-", "color": "negro" },
            { "kind": "Check", "text": "Comprueba." }
          ]
        }
        """);

    // Datos del lab: OUT→G34, GND→GND, VCC→V (probar_conexiones.py del proyecto final).
    private static Guide Esp32Fc51() => GuideJson.Read("""
        {
          "title": "ESP32 + FC-51",
          "steps": [
            { "kind": "Place", "text": "Coloca el ESP32.", "reference": "U1", "definitionId": "esp32_devkit_30p", "suggestedHole": "j30" },
            { "kind": "Place", "text": "Deja el FC-51 fuera.", "reference": "U2", "definitionId": "fc-51" },
            { "kind": "Connect", "text": "VIN a VCC.", "from": "U1.VIN", "to": "U2.VCC" },
            { "kind": "Connect", "text": "GND a GND.", "from": "U1.GND", "to": "U2.GND" },
            { "kind": "Connect", "text": "OUT a G34.", "from": "U2.OUT", "to": "U1.G34" },
            { "kind": "Check", "text": "Comprueba." }
          ]
        }
        """);

    [Fact]
    public void Json_round_trip_and_validation()
    {
        var g = LedWithButton();
        Assert.Equal(9, g.Steps.Count);
        Assert.Equal(new Hole("e", 10), GuideStep.ParseHole("e10"));
        Assert.Equal(new Hole("top+", 5), GuideStep.ParseHole("top+5"));
        Assert.Equal(P("V1", "+V1"), GuideStep.ParsePin("V1.+V1"));
        Assert.Equal(g.Steps.Count, GuideJson.Read(GuideJson.Write(g)).Steps.Count);
        Assert.Throws<System.Text.Json.JsonException>(() => GuideJson.Read("""{"steps":[{"kind":"Connect","text":"x","from":"R1.1"}]}"""));
        Assert.Throws<FormatException>(() => GuideJson.Read("""{"steps":[{"kind":"Place","text":"x","reference":"R1","definitionId":"a","suggestedHole":"zz"}]}"""));
    }

    [Fact]
    public void Led_with_button_advances_by_nets_not_positions_and_reports_missing_and_extra()
    {
        var guide = LedWithButton();
        var views = new CircuitViews(TestCatalog.Create());
        var progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.Equal(0, progress.FirstPending);
        Assert.Equal(8, progress.Missing.Count);

        // Colocado en otro sitio que el sugerido y en otro orden: las redes son lo que cuenta.
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 40));
        var s = views.AddComponent("pulsador_6x6", anchor3D: new Hole("j", 50));
        var d = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 45));
        var v = views.AddComponent("fuente_dc");
        progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.Equal(4, progress.FirstPending);
        Assert.Equal(r, progress.Mapping["R1"]);
        Assert.Equal(s, progress.Mapping["S1"]);
        Assert.Empty(progress.Extra);

        views.Connect3D(Terminal.Of(P(v, "+")), Terminal.Of(new Hole("f", 50)));
        // La pata 3 está unida por dentro a la 1: la guía pide la 1 pero la 3 vale igual.
        views.Connect3D(Terminal.Of(new Hole("f", 53)), Terminal.Of(new Hole("a", 40)), "rojo");
        progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.True(progress.Done[4]);
        Assert.False(progress.Done[5]);
        var wrong = Assert.Single(progress.Extra);
        Assert.StartsWith("Sobra el cable", wrong, StringComparison.Ordinal);
        Assert.Contains(P(s, "3").ToString(), wrong, StringComparison.Ordinal);

        views.Disconnect3D(views.Layout.Wires[^1].Id);
        views.Connect3D(Terminal.Of(new Hole("a", 50)), Terminal.Of(new Hole("a", 40)));
        views.Connect3D(Terminal.Of(new Hole("a", 44)), Terminal.Of(new Hole("a", 46)));
        views.Connect3D(Terminal.Of(new Hole("a", 45)), Terminal.Of(P(v, "-")));
        progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.True(progress.Complete);
        Assert.Empty(progress.Missing);
        Assert.Empty(progress.Extra);

        // Una pieza de más sobra y el paso «comprobar» deja de cumplirse.
        var extra = views.AddComponent("resistencia_330");
        progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.False(progress.Done[^1]);
        Assert.Contains(progress.Extra, e => e.Contains(extra, StringComparison.Ordinal));
        // Entre dos resistencias iguales se elige la que cumple las conexiones.
        Assert.Equal(r, progress.Mapping["R1"]);
    }

    [Fact]
    public void Esp32_and_fc51_lab_matches_the_project_wiring()
    {
        var guide = Esp32Fc51();
        var views = new CircuitViews(TestCatalog.Create());
        var u = views.AddComponent("esp32_devkit_30p", anchor3D: new Hole("j", 30));
        var f = views.AddComponent("fc-51");
        views.Connect3D(Terminal.Of(P(u, "VIN")), Terminal.Of(P(f, "VCC")), "rojo");
        views.Connect3D(Terminal.Of(P(u, "GND")), Terminal.Of(P(f, "GND")), "negro");
        var progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.Equal(4, progress.FirstPending);
        Assert.Equal("OUT a G34.", Assert.Single(progress.Missing));

        // OUT a G35 en vez de G34: sobra ese cable y sigue faltando el bueno.
        views.Connect3D(Terminal.Of(P(f, "OUT")), Terminal.Of(P(u, "G35")));
        progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.Single(progress.Extra);
        views.Disconnect3D(views.Layout.Wires[^1].Id);
        views.Connect3D(Terminal.Of(P(f, "OUT")), Terminal.Of(P(u, "G34")), "amarillo");
        progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog);
        Assert.True(progress.Complete);
        Assert.Empty(CircuitAnalysis.Warnings(views.Circuit, views.Catalog));
    }

    [Fact]
    public void Session_highlights_the_target_and_only_advances_when_the_step_is_met()
    {
        var session = new EditorSession(TestCatalog.Create());
        session.OpenGuide(LedWithButton());
        session.Settle();
        Assert.Equal(4, session.GuideMarkers().Count()); // las cuatro patas del pulsador en j10
        Assert.False(session.GuideNext());
        session.Views.AddComponent("pulsador_6x6", anchor3D: new Hole("j", 10));
        session.ViewsChanged();
        session.Settle();
        Assert.True(session.GuideNext());
        Assert.Equal(1, session.GuideStep);
        Assert.Equal(2, session.GuideMarkers().Count());
        session.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        session.Views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 30));
        session.Views.AddComponent("fuente_dc");
        session.ViewsChanged();
        session.Settle();
        Assert.True(session.GuideNext());
        Assert.True(session.GuideNext());
        Assert.True(session.GuideNext());
        Assert.Equal(4, session.GuideStep);
        Assert.Equal([P("V1", "+"), P("S1", "1")], session.GuidePins().ToList());
        Assert.Equal(2, session.GuideMarkers().Count());
        Assert.False(session.GuideNext());
    }

    [Fact]
    public void Example_guides_parse_and_connect_only_placed_references()
    {
        var dir = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(dir, "guias"))) dir = Path.GetDirectoryName(dir) ?? throw new DirectoryNotFoundException("No está guias/.");
        var files = Directory.GetFiles(Path.Combine(dir, "guias"), "*.json");
        Assert.Equal(5, files.Length);
        foreach (var file in files)
        {
            var g = GuideJson.ReadFile(file);
            Assert.NotEmpty(g.Title);
            var placed = g.Steps.Where(s => s.Kind == GuideStepKind.Place).Select(s => s.Reference).ToHashSet(StringComparer.Ordinal);
            foreach (var s in g.Steps.Where(s => s.Kind == GuideStepKind.Connect))
            {
                if (!GuideStep.IsHole(s.From!)) Assert.Contains(GuideStep.ParsePin(s.From!).Component, placed);
                if (!GuideStep.IsHole(s.To!)) Assert.Contains(GuideStep.ParsePin(s.To!).Component, placed);
            }
            Assert.Equal(GuideStepKind.Check, g.Steps[^1].Kind);
        }
    }
}
