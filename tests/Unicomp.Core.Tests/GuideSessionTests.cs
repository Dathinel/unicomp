// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;
using Vec3 = System.Numerics.Vector3;

namespace Unicomp.Core.Tests;

/// <summary>C2 (diseno.md §3.5): color obligatorio, «comprobar» sin errores, «Colocar», Anterior y Reiniciar, progreso reutilizado, guía en el archivo y las guías de serie.</summary>
public class GuideSessionTests
{
    private static PinRef P(string reference, string pin) => new(reference, pin);

    private static Ray Over(Hole hole, BoardSet board) => new(board.Position(hole).ToNumerics() + Vec3.UnitY * 0.1f, -Vec3.UnitY);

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

    // El color de la guía es obligatorio cuando se evalúa con el 3D (algún cable físico de esa red lo lleva); sin 3D no se exige.
    [Fact]
    public void Required_color_blocks_the_step_until_a_wire_of_that_color_joins_the_net()
    {
        var guide = LedWithButton();
        var views = new CircuitViews(TestCatalog.Create());
        var s = views.AddComponent("pulsador_6x6", anchor3D: new Hole("j", 10));
        var v = views.AddComponent("fuente_dc");
        views.Connect3D(Terminal.Of(P(v, "+")), Terminal.Of(new Hole("f", 10)), "verde");
        var progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout);
        Assert.False(progress.Done[4]);
        Assert.Equal("El cable de V1.+ a S1.1 tiene que ser rojo.", Assert.Single(progress.Extra));
        Assert.True(GuideRunner.Evaluate(guide, views.Circuit, views.Catalog).Done[4]);

        views.SetWireColor(views.Layout.Wires[0].Id, "rojo");
        progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout);
        Assert.True(progress.Done[4]);
        Assert.Empty(progress.Extra);
        Assert.Equal(s, progress.Mapping["S1"]);
    }

    [Fact]
    public void Required_color_accepts_pin_named_by_alias()
    {
        var guide = GuideJson.Read("""
            {
              "title": "LED con alias",
              "steps": [
                { "kind": "Place", "text": "Coloca el LED.", "reference": "D1", "definitionId": "led_5mm_rojo", "suggestedHole": "c30" },
                { "kind": "Place", "text": "Pon la fuente.", "reference": "V1", "definitionId": "fuente_dc" },
                { "kind": "Connect", "text": "+ al ánodo.", "from": "D1.anodo", "to": "V1.+", "color": "rojo" },
                { "kind": "Check", "text": "Comprueba." }
              ]
            }
            """);
        var views = new CircuitViews(TestCatalog.Create());
        var d = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 30));
        var v = views.AddComponent("fuente_dc");
        views.Connect3D(Terminal.Of(P(v, "+")), Terminal.Of(P(d, "A")), "verde");
        var progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout);
        Assert.False(progress.Done[2]);
        Assert.Equal("El cable de D1.anodo a V1.+ tiene que ser rojo.", Assert.Single(progress.Extra));

        views.SetWireColor(views.Layout.Wires[0].Id, "rojo");
        progress = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout);
        Assert.True(progress.Done[2]);
        Assert.Empty(progress.Extra);
    }

    [Fact]
    public void Check_step_does_not_pass_with_an_error_warning()
    {
        var guide = GuideJson.Read("""{"title":"g","steps":[{"kind":"Place","text":"led","reference":"D1","definitionId":"led_5mm_rojo"},{"kind":"Check","text":"ok"}]}""");
        var views = new CircuitViews(TestCatalog.Create());
        views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        var error = new CircuitWarning("LED_SIN_RESISTENCIA", "LED1", "se quema", Severity.Error);
        var warning = new CircuitWarning("PIN_A_MEDIAS", "LED1", "pata al aire", Severity.Warning);
        Assert.True(GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout, [warning]).Complete);
        var blocked = GuideRunner.Evaluate(guide, views.Circuit, views.Catalog, views.Layout, [error]);
        Assert.True(blocked.Done[0]);
        Assert.False(blocked.Done[1]);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void The_rotation_of_a_guide_step_is_relative_to_its_board(int boardRotation)
    {
        const string json = """
            {
              "version": 1,
              "title": "Placa girada",
              "steps": [
                { "kind": "Place", "text": "Resistencia en la fila c, columnas 20 a 24.", "reference": "R1", "definitionId": "resistencia_330", "suggestedHole": "c20" },
                { "kind": "Check", "text": "Comprueba." }
              ]
            }
            """;
        var session = new EditorSession(TestCatalog.Create());
        Assert.True(session.Views.MoveBoard(0, Vector3.Zero, boardRotation));
        session.ViewsChanged();
        session.OpenGuide(GuideJson.Read(json));
        var expected = new[] { new Hole("c", 20), new Hole("c", 24) };

        Assert.Equal(expected.Select(h => session.Board.Position(h).ToNumerics()), session.GuideMarkers());
        Assert.Empty(GuideValidator.Validate(json, session.Views.Catalog, session.Board));
        Assert.True(session.GuidePlace());
        session.Click(Over(new Hole("c", 20), session.Board));
        Assert.Null(session.Notice);
        var placed = session.Views.Layout.PlacementOf(session.Selected!)!;
        Assert.Equal(expected, AutoPlace3D.PinHoles(session.Board, placed, session.Views.Circuit, session.Views.Catalog).Select(x => x.Hole));
    }

    [Fact]
    public void Placing_a_guide_step_whose_board_is_missing_says_so_instead_of_an_empty_ghost()
    {
        var session = new EditorSession(TestCatalog.Create());
        session.OpenGuide(GuideJson.Read("""
            { "title": "Dos placas", "steps": [
                { "kind": "Place", "text": "Resistencia en la segunda placa.", "reference": "R1", "definitionId": "resistencia_330", "suggestedHole": "2:j30" },
                { "kind": "Check", "text": "Comprueba." } ] }
            """));

        Assert.False(session.GuidePlace());
        Assert.Equal(EditorMode.Select, session.Mode);
        Assert.Contains("placa 2", session.Notice, StringComparison.Ordinal);
        Assert.Empty(session.GuideMarkers());

        session.AddBoard(BreadboardKind.Points830);
        Assert.True(session.GuidePlace());
        Assert.Equal(new Hole("j", 30, 1), session.Ghost!.Anchor);
    }

    [Fact]
    public void Session_places_from_the_guide_moves_back_and_resets()
    {
        var session = new EditorSession(TestCatalog.Create());
        session.OpenGuide(LedWithButton());
        session.Settle();
        Assert.False(session.GuidePrevious());

        // «Colocar» con hueco: el fantasma ya sobre j10 a la espera del clic.
        Assert.True(session.GuidePlace());
        Assert.Equal(EditorMode.Place, session.Mode);
        Assert.Equal("pulsador_6x6", session.Placing);
        Assert.Equal(new Hole("j", 10), session.Ghost!.Anchor);
        session.Click(Over(new Hole("j", 10), session.Board));
        Assert.Equal(EditorMode.Select, session.Mode);
        Assert.Equal(new Hole("j", 10), session.Views.Layout.PlacementOf(session.Selected!)!.Anchor);
        session.Settle();
        Assert.True(session.GuideNext());
        Assert.False(session.GuideNext());
        Assert.True(session.GuidePrevious());
        Assert.Equal(0, session.GuideStep);
        Assert.True(session.GuideNext());
        session.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        session.Views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 30));
        session.ViewsChanged();
        session.Settle();
        Assert.True(session.GuideNext());
        Assert.True(session.GuideNext());
        Assert.Equal(3, session.GuideStep);

        // Sin hueco sugerido (la fuente): la pieza queda colocada junto a la placa y seleccionada.
        Assert.True(session.GuidePlace());
        Assert.Equal(EditorMode.Select, session.Mode);
        Assert.Equal("fuente_dc", session.Views.Circuit.Component(session.Selected!).DefinitionId);
        Assert.Null(session.Views.Layout.PlacementOf(session.Selected!)!.Anchor);
        session.Settle();
        Assert.True(session.GuideNext());
        Assert.False(session.GuidePlace());

        // Giro del paso: un ESP32 con rotación 90 en j30 nace con el fantasma girado.
        session.OpenGuide(GuideJson.Read("""{"title":"g","steps":[{"kind":"Place","text":"esp","reference":"U1","definitionId":"esp32_devkit_30p","suggestedHole":"j30","rotation":90},{"kind":"Check","text":"ok"}]}"""));
        Assert.True(session.GuidePlace());
        Assert.Equal(90, session.PlacingRotation);
        Assert.Equal(90, session.Ghost!.RotationDegrees);
        session.GuideReset();
        Assert.Equal(0, session.GuideStep);
    }

    // El progreso se calcula una vez por estado de redes, colores y errores; un cambio solo de avisos lo reutiliza.
    [Fact]
    public void Progress_is_reused_while_nets_colors_and_errors_do_not_change()
    {
        var session = new EditorSession(TestCatalog.Create());
        var views = session.Views;
        var v = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        views.Connect3D(Terminal.Of(P(v, "+")), Terminal.Of(new Hole("a", 20)), "rojo");
        session.OpenGuide(LedWithButton());
        session.Settle();
        var first = session.GuideProgress;
        Assert.NotNull(first);
        Assert.Equal(r, first.Mapping["R1"]);

        views.SetWireColor(views.Layout.Wires[0].Id, "rojo");
        session.ViewsChanged();
        session.Settle();
        Assert.Same(first, session.GuideProgress);

        views.SetWireColor(views.Layout.Wires[0].Id, "azul");
        session.ViewsChanged();
        session.Settle();
        Assert.NotSame(first, session.GuideProgress);
        var recolored = session.GuideProgress;

        views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 30));
        session.ViewsChanged();
        session.Settle();
        Assert.NotSame(recolored, session.GuideProgress);
        Assert.True(session.GuideProgress!.Done[2]);
    }

    [Fact]
    public void Guide_path_and_step_survive_save_and_load()
    {
        var path = Path.Combine(Path.GetTempPath(), $"unicomp-guia-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, GuideJson.Write(LedWithButton()));
        try
        {
            var session = new EditorSession(TestCatalog.Create());
            session.OpenGuide(GuideJson.ReadFile(path), path);
            session.Views.AddComponent("pulsador_6x6", anchor3D: new Hole("j", 10));
            session.ViewsChanged();
            session.Settle();
            Assert.True(session.GuideNext());
            var file = new MemoryStream();
            session.Save(file, null);
            file.Position = 0;
            var other = new EditorSession(TestCatalog.Create());
            other.Load(file);
            Assert.Equal(path, other.GuidePath);
            Assert.Equal(1, other.GuideStep);
            Assert.Equal("LED con pulsador", other.Guide!.Title);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // pendientes.md: el Pulsador_6x6 real (4,5 × 6,5 mm) solo cae en huecos girado 90° a caballo del canal; así lo pide led-con-pulsador.json.
    [Fact]
    public void Real_push_button_rotated_90_straddles_the_channel_with_its_two_contacts_apart()
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var board = new Breadboard(BreadboardKind.Points830);
        var def = catalog.Get("Pulsador_6x6");
        var holes = AutoPlace3D.PinHoles(board, AutoPlace3D.PlacementAt(board, def, "S1", new Hole("e", 10), 90), def).ToDictionary(x => x.Pin, x => x.Hole);
        Assert.Equal(new Hole("e", 10), holes["1"]);
        Assert.Equal(new Hole("e", 8), holes["2"]);
        Assert.Equal(new Hole("f", 10), holes["3"]);
        Assert.Equal(new Hole("f", 8), holes["4"]);
        Assert.NotEqual(board.NetOf(holes["1"]), board.NetOf(holes["2"]));
        // Recto en el mismo hueco de la guía, las patas 2 y 4 (a 4,5 mm) caen en el canal: la guía vieja era imposible.
        Assert.Contains(AutoPlace3D.PinHoles(board, AutoPlace3D.PlacementAt(board, def, "S1", new Hole("e", 10), 0), def), x => !board.IsValid(x.Hole));
        var shipped = GuideJson.ReadFile(Path.Combine(RepositoryRoot(), "guias", "led-con-pulsador.json")).Steps[0];
        Assert.Equal(("e10", 90), (shipped.SuggestedHole, shipped.Rotation));
    }

    [Fact]
    public void Example_guides_explain_every_step()
    {
        var files = Directory.GetFiles(Path.Combine(RepositoryRoot(), "guias"), "*.json");
        Assert.Equal(5, files.Length);
        foreach (var file in files)
        {
            var g = GuideJson.ReadFile(file);
            Assert.All(g.Steps, s => Assert.False(string.IsNullOrWhiteSpace(s.Explanation), $"{Path.GetFileName(file)}: «{s.Text}» sin explicación."));
        }
    }

    private static string RepositoryRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(dir, "guias"))) dir = Path.GetDirectoryName(dir) ?? throw new DirectoryNotFoundException("No está guias/.");
        return dir;
    }
}
