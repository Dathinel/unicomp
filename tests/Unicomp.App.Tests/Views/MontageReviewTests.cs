// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Rodaje.App.Tests.Support;
using Unicomp.App.Services.Capture;
using Unicomp.App.Tests.Theme;
using Unicomp.App.Views.Canvas.Logic;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Nets;

namespace Unicomp.App.Tests.Views;

public sealed class MontageReviewTests
{
    private static readonly string Root = NoLooseColorsTest.RepositoryRoot();
    private static ComponentCatalog Catalog() => CatalogJson.ReadFile(Path.Combine(Root, "tests", "Unicomp.Core.Tests", "Datos", "catalogo.json"));

    [Fact]
    public void A_capture_of_a_guide_that_needs_another_board_names_the_missing_board()
    {
        using var dir = new TempDirectory();
        string path = dir.File("guia.json");
        File.WriteAllText(path, """{"title":"Dos placas","steps":[{"kind":"Place","text":"resistencia","reference":"R1","definitionId":"Resistencia_1k","suggestedHole":"2:j30"},{"kind":"Check","text":"comprobar"}]}""");
        var session = new EditorSession(Catalog());
        using var live = session.Live;

        string? problem = CaptureRun.Open(session, new CaptureOptions(path, dir.Path));

        Assert.Contains("placa 2", problem, StringComparison.Ordinal);
        Assert.Contains("Añadir placa", problem, StringComparison.Ordinal);
        Assert.Empty(session.Views.Circuit.Components);
        Assert.Equal(EditorMode.Select, session.Mode);
    }

    [Fact]
    public void Pin_priorities_follow_the_actual_selection_hover_and_circuit_connections()
    {
        var session = new EditorSession(Catalog());
        using var live = session.Live;
        var r = session.Views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 10));
        var d = session.Views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", 20));
        session.Views.Connect(new PinRef(r, "2"), new PinRef(d, "A"));
        session.ViewsChanged();

        var pins = LabelLayout.Pins(session, null).ToList();
        Assert.Equal(2, pins.Count(p => p.Priority == LabelPriority.ConnectedPin));
        Assert.Equal(2, pins.Count(p => p.Priority == LabelPriority.Pin));
        session.SelectReference(r);
        pins = LabelLayout.Pins(session, d).ToList();
        Assert.All(pins, p => Assert.Equal(LabelPriority.Focused, p.Priority));
    }
}
