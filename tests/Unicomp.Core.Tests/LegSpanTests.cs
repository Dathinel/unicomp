// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Vec3 = System.Numerics.Vector3;
using Unicomp.Core.Bom;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>B9: separación de patas por instancia (<c>ComponentInstance.LegSpan</c>): PinHoles y Fits la respetan, el inspector y el arrastre de la pata la cambian con deshacer, el tubo de la pata doblada termina en el hueco y la BOM no cambia.</summary>
public class LegSpanTests
{
    private static readonly Breadboard Board = new(BreadboardKind.Points830);

    [Theory]
    [InlineData(null)]
    [InlineData(7)]
    public void An_oblique_ray_grabs_the_visible_leg_instead_of_the_buried_tip(int? span)
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var s = new EditorSession(catalog);
        var r = s.Views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 20));
        if (span is { } n) s.Views.SetLegSpan(r, n);
        s.ViewsChanged();
        s.SelectReference(r);
        var target = Board.Position(new Hole("c", 20 + (span ?? 4))).ToNumerics() + Vec3.UnitY * 0.0005f;
        var direction = new Vec3(0, -MathF.Sin(0.5f), -MathF.Cos(0.5f));
        var ray = new Ray(target - direction * 0.1f, direction);
        var tip = AutoPlace3D.PinPosition(Board, s.Views.Layout.PlacementOf(r)!, catalog.Get("Resistencia_330"), span, "2").Position;
        Assert.True(ray.DistanceTo(tip.ToNumerics()) > 0.005f);

        s.PressAt(ray, new Point2(100, 100));
        Assert.True(s.MoveTo(Over(new Hole("c", 26)), new Point2(120, 100)));
        Assert.Equal((r, "2"), s.LegDrag);
        Assert.True(s.ReleaseAt(Over(new Hole("c", 26)), new Point2(120, 100)));
        Assert.Equal(6, s.Views.Circuit.Component(r).LegSpan);
        Assert.Null(s.Notice);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_bent_leg_is_picked_along_the_visible_geometry_drawn_by_LegMesh(bool axial)
    {
        var catalog = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));
        var s = new EditorSession(catalog);
        var r = s.Views.AddComponent("Resistencia_330", anchor3D: new Hole("c", 20));
        s.Views.SetLegSpan(r, 9);
        s.ViewsChanged();
        s.SelectReference(r);
        var pin = catalog.Get("Resistencia_330").Pin("2");
        var box = new Aabb(new Vector3(axial ? 0.003f : pin.Position.X - LegMesh.Radius, pin.Position.Y, -LegMesh.Radius),
            new Vector3(pin.Position.X + LegMesh.Radius, 0.003f + LegMesh.Radius, LegMesh.Radius));
        var route = s.LegRoute(r, "2", box);
        int horizontal = axial ? 0 : 1;
        var target = ((route.Points[horizontal] + route.Points[horizontal + 1]) * 0.5f).ToNumerics();
        var direction = new Vec3(0, -MathF.Sin(0.5f), -MathF.Cos(0.5f));
        var ray = new Ray(target - direction * 0.1f, direction);
        Assert.True(ray.DistanceTo(s.TerminalPosition(Terminal.Of(new PinRef(r, "2")))!.Value) > 0.004f);

        Assert.Equal(Terminal.Of(new PinRef(r, "2")), s.TerminalAt(ray));
        s.PressAt(ray, new Point2(100, 100));
        s.MoveTo(Over(new Hole("c", 28)), new Point2(120, 100));
        Assert.Equal((r, "2"), s.LegDrag);
        s.ReleaseAt(Over(new Hole("c", 28)), new Point2(120, 100));
        Assert.Equal(8, s.Views.Circuit.Component(r).LegSpan);
    }

    private static Ray Over(Hole hole) => Over(Board.Position(hole).ToNumerics());

    private static Ray Over(Vec3 p) => new(new Vec3(p.X, 0.2f, p.Z), -Vec3.UnitY);

    private static List<string> Bom(CircuitViews views) =>
        BillOfMaterials.Build(views.Circuit, views.Layout, views.Catalog).Components.Select(l => $"{l.Name};{l.Quantity};{l.Value};{string.Join(" ", l.References)}").ToList();

    private static List<string> Holes(CircuitViews views, string reference) =>
        AutoPlace3D.PinHoles(views.Layout.NewBoard(), views.Layout.PlacementOf(reference)!, views.Circuit, views.Catalog).Select(x => x.Hole.ToString()).ToList();

    [Fact]
    public void PinHoles_respects_the_instance_span_only_for_two_legged_footprints()
    {
        var catalog = TestCatalog.Create();
        var r330 = catalog.Get("resistencia_330");
        var placed = AutoPlace3D.PlacementAt(Board, r330, "R1", new Hole("c", 20), 0);
        Assert.Equal(["c20", "c24"], AutoPlace3D.PinHoles(Board, placed, r330).Select(x => x.Hole.ToString()));
        Assert.Equal(["c20", "c23"], AutoPlace3D.PinHoles(Board, placed, r330, 3).Select(x => x.Hole.ToString()));
        Assert.Equal(["c20", "c27"], AutoPlace3D.PinHoles(Board, placed, r330, 7).Select(x => x.Hole.ToString()));
        // Girada 90° desde a10 baja por la columna: con 3 huecos la segunda pata cae en d10, con 7 cruza el canal (3 pasos) hasta f10 y con 6 queda en el canal.
        var vertical = AutoPlace3D.PlacementAt(Board, r330, "R1", new Hole("a", 10), 90);
        Assert.Equal("d10", AutoPlace3D.PinHoles(Board, vertical, r330, 3).Last().Hole.ToString());
        Assert.Equal("f10", AutoPlace3D.PinHoles(Board, vertical, r330, 7).Last().Hole.ToString());
        Assert.False(Board.IsValid(AutoPlace3D.PinHoles(Board, vertical, r330, 6).Last().Hole));
        // El LED abre hacia el otro lado (K en +1) y un electrolítico hacia -1: el signo de la huella se conserva.
        var led = catalog.Get("led_5mm_rojo");
        Assert.Equal(["c22", "c20"], AutoPlace3D.PinHoles(Board, AutoPlace3D.PlacementAt(Board, led, "LED1", new Hole("c", 20), 0), led, 2).Select(x => x.Hole.ToString()));
        var cap = r330 with { Id = "electrolitico", Footprint = new(Breadboard.Pitch, [new("1", 0, 0), new("2", -1, 0)]) };
        Assert.Equal(["c20", "c17"], AutoPlace3D.PinHoles(Board, AutoPlace3D.PlacementAt(Board, cap, "C1", new Hole("c", 20), 0), cap, 3).Select(x => x.Hole.ToString()));
        // Un potenciómetro (tres patas) y un DIP no admiten separación: la ignoran.
        var pot = catalog.Get("potenciometro_10k");
        Assert.False(AutoPlace3D.CanSpan(pot.Footprint));
        Assert.False(AutoPlace3D.CanSpan(catalog.Get("dip8").Footprint));
        var potPlaced = AutoPlace3D.PlacementAt(Board, pot, "RV1", new Hole("c", 20), 0);
        Assert.Equal(AutoPlace3D.PinHoles(Board, potPlaced, pot), AutoPlace3D.PinHoles(Board, potPlaced, pot, 5));
        Assert.Null(AutoPlace3D.LegSpanOf(pot, 5));
        Assert.Equal(4, AutoPlace3D.LegSpanOf(r330, null));
        Assert.Equal(6, AutoPlace3D.LegSpanOf(r330, 6));
    }

    [Fact]
    public void LegSpanBetween_wants_the_same_row_or_column_a_whole_number_of_steps_and_the_footprint_side()
    {
        var r330 = TestCatalog.Create().Get("resistencia_330");
        Assert.Equal(3, AutoPlace3D.LegSpanBetween(Board, r330, new Hole("c", 20), new Hole("c", 23), 0));
        Assert.Equal(7, AutoPlace3D.LegSpanBetween(Board, r330, new Hole("c", 20), new Hole("c", 27), 0));
        Assert.Null(AutoPlace3D.LegSpanBetween(Board, r330, new Hole("c", 20), new Hole("d", 23), 0));
        Assert.Null(AutoPlace3D.LegSpanBetween(Board, r330, new Hole("c", 20), new Hole("c", 17), 0));
        Assert.Null(AutoPlace3D.LegSpanBetween(Board, r330, new Hole("c", 20), new Hole("c", 20), 0));
        Assert.Equal(3, AutoPlace3D.LegSpanBetween(Board, r330, new Hole("c", 20), new Hole("c", 17), 180));
        Assert.Equal(9, AutoPlace3D.LegSpanBetween(Board, r330, new Hole("a", 10), new Hole("h", 10), 90));
        Assert.Null(AutoPlace3D.LegSpanBetween(Board, r330, new Hole("a", 10), new Hole("h", 11), 90));
    }

    [Fact]
    public void SetLegSpan_moves_the_leg_with_its_wires_undoes_keeps_the_bom_and_survives_ReplaceDefinition_and_the_file()
    {
        var catalog = TestCatalog.Create();
        var views = new CircuitViews(catalog);
        var v = views.AddComponent("fuente_dc");
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        views.Connect3D(Terminal.Of(new PinRef(v, "+")), Terminal.Of(new Hole("a", 24)), "rojo");
        var bom = Bom(views);

        views.SetLegSpan(r, 3);
        Assert.Equal(3, views.Circuit.Component(r).LegSpan);
        Assert.Equal(["c20", "c23"], Holes(views, r));
        Assert.Equal("patas de R1", views.History.UndoLabel);
        // El cable que llegaba a la columna 24 sigue a la pata a la 23 y la red se conserva.
        Assert.Equal(new Hole("a", 23), Assert.Single(views.Layout.Wires).B.Hole);
        Assert.True(views.Circuit.Connected(new PinRef(v, "+"), new PinRef(r, "2")));
        Assert.Equal(bom, Bom(views));

        views.Undo();
        Assert.Null(views.Circuit.Component(r).LegSpan);
        Assert.Equal(["c20", "c24"], Holes(views, r));
        Assert.Equal(new Hole("a", 24), Assert.Single(views.Layout.Wires).B.Hole);
        views.Redo();
        Assert.Equal(["c20", "c23"], Holes(views, r));

        // Cambiar de modelo (B12) conserva la separación; volver a la de la huella la deja en null.
        var r1k = catalog.Get("resistencia_330") with { Id = "resistencia_1k", Electrical = catalog.Get("resistencia_330").Electrical with { Value = 1000 } };
        var views2 = new CircuitViews(catalog with { Components = [.. catalog.Components, r1k] }, views.Assembly);
        views2.ReplaceDefinition(r, "resistencia_1k");
        Assert.Equal(3, views2.Circuit.Component(r).LegSpan);
        Assert.Equal(["c20", "c23"], Holes(views2, r));
        views2.SetLegSpan(r, 4);
        Assert.Null(views2.Circuit.Component(r).LegSpan);
        Assert.Equal(["c20", "c24"], Holes(views2, r));
        views2.SetLegSpan(r, 7, anchor: new Hole("c", 16));
        Assert.Equal((new Hole("c", 16), 7), (views2.Layout.PlacementOf(r)!.Anchor, views2.Circuit.Component(r).LegSpan));
        Assert.Equal(["c16", "c23"], Holes(views2, r));

        var json = AssemblyJson.Write(views2.Assembly);
        Assert.Contains("\"legSpan\": 7", json, StringComparison.Ordinal);
        Assert.Equal(7, AssemblyJson.Read(json).Circuit.Component(r).LegSpan);
        Assert.Equal(FormatVersion.Current, AssemblyJson.Read(json).Version);
    }

    [Fact]
    public void Dragging_a_leg_in_3D_bends_it_to_a_hole_of_the_same_row_and_refuses_the_rest()
    {
        var s = new EditorSession(TestCatalog.Create());
        s.BeginPlace("resistencia_330");
        s.MoveCursor(Over(new Hole("c", 20)));
        s.Click(Over(new Hole("c", 20)));
        Assert.Equal("R1", s.Selected);
        var def = s.Views.Catalog.Get("resistencia_330");
        // La pata ya doblada se coge por su hueco, no por donde la trae el modelo.
        Ray Pin(string pin) => Over(AutoPlace3D.PinPosition(Board, s.Views.Layout.PlacementOf("R1")!, def, s.Views.Circuit.Component("R1").LegSpan, pin).Position.ToNumerics());

        // Pulsar sobre la pata 2 y arrastrar más del umbral: la sesión se queda el gesto (no orbita) y marca en rojo lo que no vale.
        s.PressAt(Pin("2"), new Point2(100, 100));
        Assert.True(s.MoveTo(Over(new Hole("d", 23)), new Point2(120, 100)));
        Assert.Equal(("R1", "2"), s.LegDrag);
        Assert.True(s.HoverBlocked);
        Assert.True(s.MoveTo(Over(new Hole("c", 23)), new Point2(130, 100)));
        Assert.False(s.HoverBlocked);
        Assert.True(s.ReleaseAt(Over(new Hole("c", 23)), new Point2(130, 100)));
        Assert.Null(s.LegDrag);
        Assert.Null(s.Notice);
        Assert.Equal(3, s.Views.Circuit.Component("R1").LegSpan);
        Assert.Equal(["c20", "c23"], Holes(s.Views, "R1"));
        Assert.Equal("patas de R1", s.Views.History.UndoLabel);
        Assert.Equal(EditorMode.Select, s.Mode);
        Assert.Single(s.BentLegs(), b => b.Reference == "R1" && b.Pin == "2" && b.Hole == new Hole("c", 23));

        // Otra fila: no cambia nada y lo dice.
        s.PressAt(Pin("2"), new Point2(100, 100));
        s.MoveTo(Over(new Hole("d", 25)), new Point2(120, 100));
        s.ReleaseAt(Over(new Hole("d", 25)), new Point2(120, 100));
        Assert.Equal("La pata tiene que ir en la fila o columna de la otra pata.", s.Notice);
        Assert.Equal(["c20", "c23"], Holes(s.Views, "R1"));

        // La pata de anclaje: la pieza se vuelve a clavar ahí y la otra pata se queda donde estaba.
        s.PressAt(Pin("1"), new Point2(100, 100));
        s.MoveTo(Over(new Hole("c", 21)), new Point2(120, 100));
        s.ReleaseAt(Over(new Hole("c", 21)), new Point2(120, 100));
        Assert.Null(s.Notice);
        Assert.Equal((new Hole("c", 21), 2), (s.Views.Layout.PlacementOf("R1")!.Anchor, s.Views.Circuit.Component("R1").LegSpan));
        Assert.Equal(["c21", "c23"], Holes(s.Views, "R1"));

        // Un hueco ocupado por otra pieza no vale; sin arrastre es un clic normal.
        s.Views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 30));
        s.ViewsChanged();
        s.SelectReference("R1");
        s.PressAt(Pin("2"), new Point2(100, 100));
        s.MoveTo(Over(new Hole("c", 30)), new Point2(140, 100));
        s.ReleaseAt(Over(new Hole("c", 30)), new Point2(140, 100));
        Assert.Equal("El hueco c30 está ocupado.", s.Notice);
        Assert.Equal(["c21", "c23"], Holes(s.Views, "R1"));
        Assert.Equal(s.Board.Position(new Hole("c", 23)).X, s.TerminalPosition(Terminal.Of(new PinRef("R1", "2")))!.Value.X, 6);
        s.PressAt(Pin("1"), new Point2(100, 100));
        Assert.True(s.ReleaseAt(Pin("1"), new Point2(101, 100)));
        Assert.Equal("R1", s.Selected);

        s.Undo();
        s.Undo();
        Assert.Equal(["c20", "c23"], Holes(s.Views, "R1"));
        s.Undo();
        Assert.Equal(["c20", "c24"], Holes(s.Views, "R1"));
        Assert.Empty(s.BentLegs());
    }

    [Fact]
    public void The_inspector_path_checks_fit_and_leaves_a_notice()
    {
        var s = new EditorSession(TestCatalog.Create());
        var r = s.Views.AddComponent("resistencia_330", anchor3D: new Hole("c", 20));
        var led = s.Views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 27));
        s.ViewsChanged();
        Assert.Equal(4, s.LegSpanOf(r));
        Assert.Equal(1, s.LegSpanOf(led));
        Assert.True(s.SetLegSpan(r, 6));
        Assert.Equal(6, s.LegSpanOf(r));
        Assert.Equal(["c20", "c26"], Holes(s.Views, r));
        Assert.False(s.SetLegSpan(r, 7));
        Assert.Equal("El hueco c27 está ocupado.", s.Notice);
        Assert.False(s.SetLegSpan(r, 50));
        Assert.Equal("No cabe: alguna pata queda fuera de la protoboard.", s.Notice);
        Assert.Equal(["c20", "c26"], Holes(s.Views, r));
        var pot = s.Views.AddComponent("potenciometro_10k", anchor3D: new Hole("f", 40));
        s.ViewsChanged();
        Assert.Null(s.LegSpanOf(pot));
        Assert.False(s.SetLegSpan(pot, 3));
    }

    [Fact]
    public void The_leg_tube_leaves_the_body_and_ends_in_the_hole_for_axial_and_radial_legs()
    {
        var catalog = TestCatalog.Create();
        var r330 = catalog.Get("resistencia_330");
        var placed = AutoPlace3D.PlacementAt(Board, r330, "R1", new Hole("c", 20), 0);
        var hole = Board.Position(new Hole("c", 23));
        // Axial: la pata original sale del cuerpo en x = 3 mm a 2 mm de alto y baja en x = 10,16 mm (pin 2 del catálogo de prueba) hasta y = 0.
        var pin2 = r330.Pin("2");
        var axialLeg = new Aabb(new Vector3(0.003f, pin2.Position.Y, -0.0003f), new Vector3(pin2.Position.X + 0.0003f, 0.0023f, 0.0003f));
        var route = LegMesh.Route(placed, pin2, axialLeg, 0, hole);
        Assert.Equal(WireShape.Straight, route.Shape);
        Assert.Equal(3, route.Points.Count);
        Assert.Equal(placed.Position.X + 0.003f, route.Start.X, 6);
        Assert.Equal(placed.Position.Y + 0.002f, route.Start.Y, 6);
        Assert.Equal(hole.X, route.End.X, 6);
        Assert.Equal(hole.Z, route.End.Z, 6);
        Assert.Equal(placed.Position.Y + pin2.Position.Y, route.End.Y, 6);
        Assert.Equal(route.Start.Y, route.Points[1].Y, 6);
        // Radial (caja estrecha): baja recta hasta 1 mm bajo el asiento, cruza y entra.
        var radialLeg = new Aabb(new Vector3(pin2.Position.X - 0.0003f, pin2.Position.Y, -0.0003f), new Vector3(pin2.Position.X + 0.0003f, 0.0005f, 0.0003f));
        route = LegMesh.Route(placed, pin2, radialLeg, 0, hole);
        Assert.Equal(4, route.Points.Count);
        Assert.Equal(placed.Position.X + pin2.Position.X, route.Start.X, 6);
        Assert.Equal(placed.Position.Y - 0.001f, route.Points[1].Y, 6);
        Assert.Equal(hole.X, route.End.X, 6);
        Assert.Equal(hole.Z, route.End.Z, 6);
        // Girada 90°: el mismo tubo acaba en el hueco de la columna.
        var vertical = AutoPlace3D.PlacementAt(Board, r330, "R1", new Hole("a", 10), 90);
        var down = Board.Position(new Hole("d", 10));
        route = LegMesh.Route(vertical, pin2, axialLeg, 0, down);
        Assert.Equal(down.X, route.End.X, 6);
        Assert.Equal(down.Z, route.End.Z, 6);
        Assert.True(LegMesh.IsLegNode("Resistencia_330_Pata_2", "2"));
        Assert.False(LegMesh.IsLegNode("Resistencia_330_Pata_2", "1"));
        Assert.True(LegMesh.IsLegNode("Electrolitico_100uF_Pata_+", "+"));
    }
}
