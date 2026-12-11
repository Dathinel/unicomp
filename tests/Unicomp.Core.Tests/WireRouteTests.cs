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
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>B8: los cables pasan por encima de la placa y de las piezas, con tres formas y doce colores guardados en montaje.json.</summary>
public class WireRouteTests
{
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    [Theory]
    [InlineData(WireShape.Arc)]
    [InlineData(WireShape.Bridge)]
    [InlineData(WireShape.Straight)]
    public void Inserted_resistor_and_led_pins_connect_at_the_surface_with_the_real_catalog(WireShape shape)
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var views = new CircuitViews(catalog);
        var r = views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 20));
        var led = views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("c", 40));
        var resistor = views.Layout.PlacementOf(r)!;
        var diode = views.Layout.PlacementOf(led)!;
        Assert.Equal(-0.006f, AutoPlace3D.PinPosition(resistor, catalog.Get("Resistencia_330").Pin("2")).Position.Y, 6);
        Assert.Equal(-0.025f, AutoPlace3D.PinPosition(diode, catalog.Get("LED_5mm_Rojo").Pin("A")).Position.Y, 6);
        views.Connect3D(Terminal.Of(new PinRef(r, "2")), Terminal.Of(new PinRef(led, "A")), shape: shape);

        foreach (var span in new[] { 4, 7 })
        {
            views.SetLegSpan(r, span);
            var route = AutoPlace3D.Route(Assert.Single(views.Layout.Wires), views.Circuit, views.Layout, catalog)!;
            Assert.Equal(Board.Position(new Hole("c", 20 + span)), route.Start);
            Assert.Equal(Board.Position(new Hole("c", 40)), route.End);
            Assert.All(route.Points, p => Assert.True(p.Y >= 0, $"{shape}: {p} bajo la placa"));
            Assert.All(Along(route), p => Assert.True(p.Y >= -1e-7f, $"{shape}: {p} bajo la placa"));
        }
    }

    /// <summary>El catálogo de prueba con el ESP32 con caja: 52 × 13 mm de planta y 12 mm de alto sobre su origen.</summary>
    private static ComponentCatalog CatalogWithEspBox()
    {
        var catalog = TestCatalog.Create();
        var esp = catalog.Get("esp32_devkit_30p") with { SizeMm = [52.4f, 28.3f, 13.2f], MinMm = [-30.9f, -14.2f, -1f] };
        return catalog with { Components = [.. catalog.Components.Where(c => c.Id != esp.Id), esp] };
    }

    private static IEnumerable<Vector3> Along(WireRoute route, int samples = 400) => Enumerable.Range(0, samples + 1).Select(i => route.At(i / (float)samples));

    private static bool Inside(Aabb box, Vector3 p) =>
        p.X > box.Min.X && p.X < box.Max.X && p.Y > box.Min.Y && p.Y < box.Max.Y && p.Z > box.Min.Z && p.Z < box.Max.Z;

    [Theory]
    [InlineData(WireShape.Arc)]
    [InlineData(WireShape.Bridge)]
    [InlineData(WireShape.Straight)]
    public void No_shape_enters_an_esp32_between_two_holes_nor_goes_under_the_surface(WireShape shape)
    {
        var views = new CircuitViews(CatalogWithEspBox());
        var esp = views.AddComponent("esp32_devkit_30p", anchor3D: new Hole("j", 30));
        var placement = views.Layout.PlacementOf(esp)!;
        var box = views.Catalog.Get("esp32_devkit_30p").Bounds!.Value.Placed(placement.Position.ToNumerics(), placement.RotationDegrees);
        var a = new Hole("f", 16);
        var b = new Hole("f", 41);
        Assert.False(Inside(box, Board.Position(a)) || Inside(box, Board.Position(b)));
        // El segmento proyectado cruza la caja y los huecos quedan cerca de ella: sin esquivar, las tres formas pasan por dentro.
        Assert.True(Board.Position(a).X < box.Min.X && Board.Position(b).X > box.Max.X);
        var blind = WireRoute.Build(shape, Board.Position(a), Vector3.Up, Board.Position(b), Vector3.Up, []);
        Assert.Contains(Along(blind), p => Inside(box, p));

        views.Connect3D(Terminal.Of(a), Terminal.Of(b), "verde", shape);
        var wire = views.Layout.Wires.Single();
        Assert.Equal(shape, wire.Shape);
        var route = AutoPlace3D.Route(wire, views.Circuit, views.Layout, views.Catalog)!;
        Assert.Equal(shape, route.Shape);
        Assert.All(Along(route), p => Assert.False(Inside(box, p), $"{p} dentro de la caja {box}"));
        Assert.All(Along(route), p => Assert.True(p.Y >= -1e-6f, $"{p} bajo la superficie"));
        Assert.True(Along(route).Max(p => p.Y) >= box.Max.Y + WireRoute.Clearance - 1e-5f);
        Assert.Equal(Board.Position(a), route.Start);
        Assert.Equal(Board.Position(b), route.End);
        Assert.True(Along(blind).Max(p => p.Y) < Along(route).Max(p => p.Y));
    }

    [Fact]
    public void A_bridge_hugs_the_board_with_right_angles_and_a_straight_wire_is_taut()
    {
        var a = Board.Position(new Hole("c", 10));
        var b = Board.Position(new Hole("c", 14));
        var bridge = WireRoute.Build(WireShape.Bridge, a, Vector3.Up, b, Vector3.Up, []);
        Assert.Equal(4, bridge.Points.Count);
        Assert.Equal((a.X, a.Z), (bridge.Points[1].X, bridge.Points[1].Z));
        Assert.Equal((b.X, b.Z), (bridge.Points[2].X, bridge.Points[2].Z));
        Assert.Equal(bridge.Points[1].Y, bridge.Points[2].Y);
        Assert.InRange(bridge.Points[1].Y, 0.001f, 0.004f);
        Assert.Equal(bridge.Points, bridge.Sample(24));
        Assert.Equal(2 * bridge.Points[1].Y + (b - a).Length, bridge.Length, 1e-6);
        Assert.True((bridge.Points[1] - bridge.At(bridge.Points[1].Y / bridge.Length)).Length < 1e-6f);

        var straight = WireRoute.Build(WireShape.Straight, a, Vector3.Up, b, Vector3.Up, []);
        Assert.Equal(4, straight.Points.Count);
        Assert.Equal(straight.Points[1].Y, straight.Points[2].Y);
        Assert.InRange(straight.Points[1].Y, 0.002f, 0.004f);
        Assert.Equal((b - a).Length + 2 * straight.Points[1].Y, straight.Length, 1e-6);
    }

    [Fact]
    public void A_wire_leaves_a_sideways_pin_along_its_direction_without_dipping()
    {
        // Pin de lado (header del FC-51) a 2,9 mm de alto hacia un hueco a la izquierda, detrás del pin.
        var pin = new Vector3(0.02f, 0.0029f, 0);
        var dir = new Vector3(1, 0, 0);
        var hole = new Vector3(-0.03f, 0, 0.01f);
        foreach (var shape in Enum.GetValues<WireShape>())
        {
            var route = WireRoute.Build(shape, pin, dir, hole, Vector3.Up, []);
            Assert.True((route.At(0.01f) - pin).X > 0, $"{shape} no sale por el pin");
            Assert.All(Along(route), p => Assert.True(p.Y >= -1e-6f, $"{shape}: {p} bajo la superficie"));
        }
    }

    [Fact]
    public void Short_hole_to_hole_wires_default_to_bridge_and_the_rest_to_arc()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        views.Connect3D(Terminal.Of(new Hole("a", 20)), Terminal.Of(new Hole("a", 25)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("e", 24)), Terminal.Of(new Hole("f", 24)), "rojo");
        views.Connect3D(Terminal.Of(new Hole("a", 30)), Terminal.Of(new Hole("a", 36)), "rojo");
        views.Connect3D(Terminal.Of(new PinRef(r, "1")), Terminal.Of(new Hole("b", 21)), "rojo");
        Assert.Equal([WireShape.Bridge, WireShape.Bridge, WireShape.Arc, WireShape.Arc], views.Layout.Wires.Select(w => w.Shape));
    }

    [Fact]
    public void Shape_and_color_change_with_undo_and_survive_the_file()
    {
        var views = new CircuitViews(TestCatalog.Create());
        views.Connect3D(Terminal.Of(new Hole("a", 20)), Terminal.Of(new Hole("a", 40)), "rojo");
        var id = views.Layout.Wires.Single().Id;
        Assert.Equal(WireShape.Arc, views.Layout.Wires.Single().Shape);

        views.SetWireShape(id, WireShape.Straight);
        Assert.Equal($"forma del cable {id}", views.History.UndoLabel);
        Assert.Equal(WireShape.Straight, views.Layout.Wires.Single().Shape);
        views.SetWireColor(id, "cian");
        Assert.Equal("cian", views.Layout.Wires.Single().Color);

        var json = AssemblyJson.Write(views.Assembly);
        Assert.Contains("\"shape\": \"Straight\"", json, StringComparison.Ordinal);
        var back = AssemblyJson.Read(json);
        Assert.Equal((WireShape.Straight, "cian"), (back.Layout3D.Wires.Single().Shape, back.Layout3D.Wires.Single().Color));

        views.History.Undo();
        views.History.Undo();
        Assert.Equal((WireShape.Arc, "rojo"), (views.Layout.Wires.Single().Shape, views.Layout.Wires.Single().Color));
        views.History.Redo();
        Assert.Equal(WireShape.Straight, views.Layout.Wires.Single().Shape);
        Assert.Throws<KeyNotFoundException>(() => views.SetWireShape("c99", WireShape.Bridge));
    }

    [Fact]
    public void The_palette_has_twelve_distinct_colors_and_a_session_draws_pending_wires_in_its_shape()
    {
        Assert.Equal(12, WireColors.Names.Count);
        Assert.Equal(12, WireColors.Names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal("rojo", WireColors.Default);
        Assert.Equal(["arco", "puente", "recto"], Enum.GetValues<WireShape>().Select(WireRoute.Display));

        var s = new EditorSession(TestCatalog.Create());
        s.NewWireShape = WireShape.Bridge;
        s.WireColor = "rosa";
        s.BeginWire();
        var ray = new Ray(s.Board.Position(new Hole("a", 10)).ToNumerics() + System.Numerics.Vector3.UnitY * 0.1f, -System.Numerics.Vector3.UnitY);
        s.Click(ray);
        s.MoveCursor(new Ray(s.Board.Position(new Hole("a", 30)).ToNumerics() + System.Numerics.Vector3.UnitY * 0.1f, -System.Numerics.Vector3.UnitY));
        var pending = s.PendingWire()!;
        Assert.Equal((WireShape.Bridge, "rosa"), (pending.Route.Shape, pending.Color));
        s.Click(new Ray(s.Board.Position(new Hole("a", 30)).ToNumerics() + System.Numerics.Vector3.UnitY * 0.1f, -System.Numerics.Vector3.UnitY));
        Assert.Equal((WireShape.Bridge, "rosa"), (s.Views.Layout.Wires.Single().Shape, s.Views.Layout.Wires.Single().Color));
    }

    private static float Peak(WireRoute route) => Enumerable.Range(0, 257).Max(i => route.At(i / 256f).Y);

    [Fact]
    public void An_arc_rises_in_proportion_to_its_length_up_to_a_ceiling()
    {
        WireRoute Arc(float length) => WireRoute.Build(WireShape.Arc, Vector3.Zero, Vector3.Up, new Vector3(length, 0, 0), Vector3.Up, []);
        // Un Dupont de 15 cm subía 4,5 cm (el 40 % de su largo en los puntos de control): ahora no pasa de 2,3.
        Assert.InRange(Peak(Arc(0.15f)), 0.015f, 0.023f);
        Assert.Equal(Peak(Arc(0.15f)), Peak(Arc(0.40f)), 5);
        // Por debajo del tope sube con el largo, y un cable corto no queda plano.
        Assert.True(Peak(Arc(0.05f)) < Peak(Arc(0.08f)));
        Assert.True(Peak(Arc(0.08f)) < Peak(Arc(0.11f)));
        Assert.InRange(Peak(Arc(0.01f)), 0.007f, 0.008f);
        // El tope no impide pasar por encima de una pieza más alta.
        var tall = new Aabb(new Vector3(0.06f, 0, -0.01f), new Vector3(0.09f, 0.05f, 0.01f));
        var over = WireRoute.Build(WireShape.Arc, Vector3.Zero, Vector3.Up, new Vector3(0.15f, 0, 0), Vector3.Up, [tall]);
        Assert.True(Peak(over) >= tall.Max.Y + WireRoute.Clearance - 1e-5f);
    }

    [Theory]
    [InlineData(WireShape.Arc)]
    [InlineData(WireShape.Bridge)]
    [InlineData(WireShape.Straight)]
    public void A_wire_that_starts_beside_a_body_and_crosses_it_goes_over_it(WireShape shape)
    {
        // El hueco queda a 1 mm de la pieza, dentro de la holgura del tubo: antes la caja se daba por «el cable nace ahí» y el cable la atravesaba.
        var box = new Aabb(new Vector3(0, -0.004f, 0), new Vector3(0.05f, 0.009f, 0.028f));
        var route = WireRoute.Build(shape, new Vector3(0.02f, 0, -0.001f), Vector3.Up, new Vector3(0.03f, 0, 0.04f), Vector3.Up, [box]);
        float peak = 0;
        for (var i = 0; i <= 256; i++)
        {
            var p = route.At(i / 256f);
            peak = MathF.Max(peak, p.Y);
            Assert.False(p.X > box.Min.X && p.X < box.Max.X && p.Z > box.Min.Z && p.Z < box.Max.Z && p.Y < box.Max.Y, $"muestra {i}: {p}");
        }
        Assert.InRange(peak, box.Max.Y + WireRoute.Clearance - 1e-5f, 0.05f);
    }

    [Fact]
    public void An_arc_that_starts_beside_a_tall_body_goes_up_and_over_instead_of_ballooning()
    {
        // Un potenciómetro de 32 mm a 1 mm del hueco del que sale un cable de 6 cm: la bezier tendría que subir a más de 10 cm.
        var tall = new Aabb(new Vector3(0.001f, 0, -0.008f), new Vector3(0.018f, 0.032f, 0.008f));
        var route = WireRoute.Build(WireShape.Arc, Vector3.Zero, Vector3.Up, new Vector3(0.06f, 0, 0), Vector3.Up, [tall]);

        var points = Along(route).ToList();
        Assert.InRange(points.Max(p => p.Y), tall.Max.Y + WireRoute.Clearance - 1e-5f, tall.Max.Y + WireRoute.Clearance + WireRoute.MaxArcRise);
        Assert.All(points, p => Assert.False(p.X > tall.Min.X && p.X < tall.Max.X && p.Z > tall.Min.Z && p.Z < tall.Max.Z && p.Y < tall.Max.Y, $"{p} atraviesa la pieza"));
        Assert.Equal((Vector3.Zero, new Vector3(0.06f, 0, 0)), (route.Start, route.End));
    }

    [Theory]
    [InlineData(WireShape.Arc)]
    [InlineData(WireShape.Bridge)]
    [InlineData(WireShape.Straight)]
    public void A_wire_from_a_terminal_sunk_in_its_own_body_leaves_it_and_goes_over_instead_of_through(WireShape shape)
    {
        var catalog = StudentTestSupport.ExportedCatalog();
        var views = new CircuitViews(catalog);
        var supply = catalog.Get("Fuente_12V_5A");
        // La fuente a la derecha de la placa: sus bornes miran a +x, hacia fuera, y el hueco queda al otro lado.
        var v = views.AddComponent(supply.Id, free3D: AutoPlace3D.OnTable(supply, "?", 0.16f, 0, 0).Position);
        views.Connect3D(Terminal.Of(new PinRef(v, "+V1")), Terminal.Of(new Hole("a", 60)), "rojo", shape);
        var placed = views.Layout.PlacementOf(v)!;
        var box = AutoPlace3D.BoxOf(supply, placed)!.Value;
        var pin = AutoPlace3D.PinPosition(placed, supply.Pin("+V1")).Position;
        Assert.True(pin.Y < box.Max.Y - 0.01f && pin.X < box.Max.X - 0.003f);

        var route = AutoPlace3D.Route(Assert.Single(views.Layout.Wires), views.Circuit, views.Layout, catalog)!;

        Assert.Equal(pin, route.Start);
        // Por detrás del borne está la carcasa: ahí el cable solo puede ir por encima de la tapa.
        Assert.All(Along(route), p => Assert.False(p.X < pin.X - 0.002f && p.X > box.Min.X && p.Z > box.Min.Z && p.Z < box.Max.Z && p.Y < box.Max.Y, $"{shape}: {p} atraviesa la fuente"));
        Assert.InRange(Along(route).Max(p => p.Y), box.Max.Y, box.Max.Y + WireRoute.Clearance + WireRoute.MaxArcRise);
    }

    [Fact]
    public void Harness_lanes_are_evenly_spaced_and_the_first_wire_to_turn_runs_on_the_side_it_turns_to()
    {
        // Tres cables que giran hacia +z en x = 1, 2, 3 y dos que giran hacia −z en x = 1, 3.
        (float, float)[] wires = [(2, 1), (1, 1), (3, 1), (3, -1), (1, -1)];
        var lanes = WireRoute.Lanes(0, wires);
        Assert.Equal(wires.Length, lanes.Distinct().Count());
        var sorted = lanes.Order().ToArray();
        for (int i = 1; i < sorted.Length; i++) Assert.Equal(WireRoute.LaneSpacing, sorted[i] - sorted[i - 1], 5);
        Assert.Equal(0, sorted.Average(), 5);
        Assert.True(lanes[1] > lanes[0] && lanes[0] > lanes[2], "hacia +z: el que gira antes, más abajo");
        Assert.True(lanes[4] < lanes[3] && lanes[3] < lanes[2], "hacia −z: el que gira antes, más arriba y por encima de los de +z");
    }

    [Fact]
    public void A_harness_wire_rises_runs_on_its_lane_turns_square_and_clears_what_it_crosses()
    {
        var start = new Vector3(0, 0.002f, 0);
        var end = new Vector3(0.1f, 0, 0.02f);
        var box = new Aabb(new Vector3(0.04f, 0, -0.01f), new Vector3(0.05f, 0.012f, 0.03f));
        var route = WireRoute.Harness(start, end, alongX: true, lane: 0.004f, [box]);
        Assert.Equal(start, route.Start);
        Assert.Equal(end, route.End);
        float h = route.Points.Max(p => p.Y);
        Assert.True(h >= box.Max.Y + WireRoute.Clearance - 1e-6f, $"pasa a {h}");
        Assert.Contains(new Vector3(0, h, 0.004f), route.Points);
        Assert.Contains(new Vector3(0.1f, h, 0.004f), route.Points);
        for (int i = 1; i < route.Points.Count; i++)
        {
            var d = route.Points[i] - route.Points[i - 1];
            Assert.Equal(2, new[] { d.X, d.Y, d.Z }.Count(c => MathF.Abs(c) < 1e-7f));
        }
    }

    [Fact]
    public void Two_harnesses_running_side_by_side_get_separate_bands_and_one_elsewhere_keeps_its_place()
    {
        float half = 2 * WireRoute.LaneSpacing;
        var centers = WireRoute.Bands([
            (true, 0.30f, half, 0.10f, 0.40f, 1, []),
            (true, 0.301f, half, 0.20f, 0.60f, 1, []),
            (true, 0.30f, half, 0.70f, 0.90f, 1, []),
            (false, 0.30f, half, 0.10f, 0.40f, 1, []),
        ]);
        Assert.Equal(0.30f, centers[0]);
        Assert.Equal(0.30f + 2 * half + WireRoute.LaneSpacing, centers[1], 5);
        Assert.Equal(0.30f, centers[2]);
        Assert.Equal(0.30f, centers[3]);
    }

    [Fact]
    public void A_harness_born_over_a_board_leaves_it_on_its_side_and_skips_what_blocks_the_way()
    {
        float half = WireRoute.LaneSpacing;
        // Preferiría 0,30 (el centro del micro), pero la placa ocupa 0,25..0,35 y, hacia abajo, una pieza 0,20..0,248 que no deja sitio entre las dos.
        var centers = WireRoute.Bands([
            (true, 0.30f, half, 0.10f, 0.40f, -1, [(0.25f, 0.35f), (0.20f, 0.248f)]),
            (true, 0.30f, half, 0.10f, 0.40f, 1, [(0.25f, 0.35f)]),
        ]);
        Assert.Equal(0.20f - half, centers[0], 5);
        Assert.Equal(0.35f + half, centers[1], 5);
    }
}
