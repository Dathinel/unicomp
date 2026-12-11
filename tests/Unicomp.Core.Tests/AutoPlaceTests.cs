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

/// <summary>B10: esquema → montaje sin duplicados ni «sin sitio» (diseno.md §5), contra el extracto real del catálogo (Datos/catalogo.json: la fuente sin huella, el pulsador que solo cabe girado, piezas con caja).</summary>
public class AutoPlaceTests
{
    private static readonly ComponentCatalog Real = CatalogJson.ReadFile(Path.Combine(AppContext.BaseDirectory, "Datos", "catalogo.json"));

    private static PinRef P(string reference, string pin) => new(reference, pin);

    private static ComponentDefinition Def(CircuitViews views, string reference) => views.Catalog.Get(views.Circuit.Component(reference).DefinitionId);

    /// <summary>Lo que hace la App al cambiar de vista: cancelar el gesto y leer todo lo que pinta.</summary>
    private static void SwitchView(EditorSession session)
    {
        session.Cancel();
        session.ViewsChanged();
        _ = session.Instances().ToList();
        _ = session.Wires().ToList();
        _ = session.PinLabels().ToList();
        _ = session.WarningIcons().ToList();
        _ = session.Schematic.Views.Schematic.Symbols.Count;
        _ = session.Unplaced;
        _ = session.Status;
    }

    /// <summary>Nada se pisa: patas en huecos válidos de las tiras, ninguna tira con dos patas (de la misma pieza o de otra), ninguna caja sobre otra.</summary>
    private static void AssertNoOverlap(CircuitViews views)
    {
        var board = views.Layout.NewBoard()!;
        var pins = views.Layout.Placements.Where(p => p.Anchor is not null)
            .SelectMany(p => AutoPlace3D.PinHoles(board, p, Def(views, p.Reference)).Select(x => (Pin: P(p.Reference, x.Pin), x.Hole))).ToList();
        Assert.All(pins, x => Assert.True(board.IsValid(x.Hole) && Breadboard.TerminalRows.Contains(x.Hole.Row), $"{x.Pin} cae en {x.Hole}"));
        foreach (var a in pins)
            foreach (var b in pins)
                if (a.Pin != b.Pin && board.NetOf(a.Hole) == board.NetOf(b.Hole))
                    Assert.Fail($"{a.Pin} y {b.Pin} comparten la tira de {a.Hole}");
        var boxes = views.Layout.Placements.Select(p => (p.Reference, Box: AutoPlace3D.BoxOf(Def(views, p.Reference), p))).Where(x => x.Box is not null).ToList();
        foreach (var a in boxes)
            foreach (var b in boxes)
                if (a.Reference != b.Reference) Assert.False(a.Box!.Value.Intersects(b.Box!.Value), $"{a.Reference} cruza {b.Reference}");
    }

    /// <summary>Un cable 3D por conexión del esquema como mucho, ninguno repetido y ninguno sin conexión que lo justifique.</summary>
    private static void AssertNoDuplicateWires(CircuitViews views)
    {
        var born = views.Layout.Wires.Where(w => w.CircuitWireId is not null).Select(w => w.CircuitWireId!).ToList();
        Assert.Equal(born.Count, born.Distinct().Count());
        Assert.All(born, id => Assert.Contains(views.Circuit.Wires, w => w.Id == id));
        var ends = views.Layout.Wires.Select(w => string.CompareOrdinal(w.A.ToString(), w.B.ToString()) < 0 ? (w.A, w.B) : (w.B, w.A)).ToList();
        Assert.Equal(ends.Count, ends.Distinct().Count());
    }

    [Fact]
    public void Daniels_sequence_places_each_piece_once_without_overlaps_or_repeated_wires()
    {
        var s = new EditorSession(Real);
        var views = s.Views;
        // Esquema: cinco piezas y sus cables.
        var v = views.AddComponent("Fuente_12V_5A");
        var r1 = views.AddComponent("Resistencia_330");
        var led1 = views.AddComponent("LED_5mm_Rojo");
        var s1 = views.AddComponent("Pulsador_6x6");
        var r2 = views.AddComponent("Resistencia_330");
        views.Connect(P(v, "+V1"), P(s1, "1"));
        views.Connect(P(s1, "2"), P(r1, "1"));
        views.Connect(P(r1, "2"), P(led1, "A"));
        views.Connect(P(led1, "K"), P(v, "-V1"));
        views.Connect(P(r2, "1"), P(s1, "2"));
        SwitchView(s);   // Montaje
        SwitchView(s);   // Esquema
        // Dos piezas más y sus cables.
        var led2 = views.AddComponent("LED_5mm_Rojo");
        var u1 = views.AddComponent("ESP32_DevKit_30P");
        views.Connect(P(r2, "2"), P(led2, "A"));
        views.Connect(P(led2, "K"), P(v, "-V1"));
        views.Connect(P(u1, "G2"), P(r2, "1"));
        views.Connect(P(u1, "GND"), P(v, "-V1"));
        SwitchView(s);   // Montaje

        Assert.Equal(7, views.Layout.Placements.Count);
        Assert.Equal(views.Circuit.Components.Select(c => c.Reference).Order(), views.Layout.Placements.Select(p => p.Reference).Order());
        Assert.Empty(s.Unplaced);
        Assert.Null(views.Layout.PlacementOf(v)!.Anchor);
        Assert.All(new[] { r1, led1, s1, r2, led2, u1 }, r => Assert.NotNull(views.Layout.PlacementOf(r)!.Anchor));
        AssertNoOverlap(views);
        // Solo los nueve cables dibujados: ninguna tira compartida inventó una conexión, y cada uno tiene su cable 3D.
        Assert.Equal(9, views.Circuit.Wires.Count);
        Assert.Equal(9, views.Layout.Wires.Count);
        AssertNoDuplicateWires(views);
    }

    [Fact]
    public void Switching_views_ten_times_changes_nothing()
    {
        var s = new EditorSession(Real);
        var r = s.Views.AddComponent("Resistencia_330");
        var led = s.Views.AddComponent("LED_5mm_Rojo");
        var v = s.Views.AddComponent("Fuente_12V_5A");
        s.Views.Connect(P(v, "+V1"), P(r, "1"));
        s.Views.Connect(P(r, "2"), P(led, "A"));
        s.Views.Connect(P(led, "K"), P(v, "-V1"));
        var json = AssemblyJson.Write(s.Views.Assembly);
        var versions = (s.Views.ElectricalVersion, s.Views.VisualVersion);

        for (var i = 0; i < 10; i++) SwitchView(s);

        Assert.Equal(json, AssemblyJson.Write(s.Views.Assembly));
        Assert.Equal(versions, (s.Views.ElectricalVersion, s.Views.VisualVersion));
        Assert.False(s.Views.History.CanRedo);
    }

    private static bool OverlapsFloor(Aabb a, Aabb b) => a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Z < b.Max.Z && b.Min.Z < a.Max.Z;

    private static Aabb Box(CircuitViews views, string reference) => AutoPlace3D.BoxOf(Def(views, reference), views.Layout.PlacementOf(reference)!)!.Value;

    [Fact]
    public void The_unplaced_notice_tells_a_module_that_does_not_fit_from_a_board_with_no_free_holes()
    {
        var s = new EditorSession(Real, new Assembly());
        var m1 = s.Views.AddComponent("Servo_SG90");
        var r1 = s.Views.AddComponent("Resistencia_330");
        Assert.Null(s.UnplacedNotice);
        Assert.Null(s.Views.Layout.PlacementOf(m1)!.Anchor);
        s.Views.Layout.Placements.RemoveAll(p => p.Reference is "M1" or "R1");
        Assert.Equal([m1, r1], s.Unplaced);
        var notice = s.UnplacedNotice!;
        Assert.Contains("M1 no cabe en la protoboard (módulo grande o sin patas para protoboard)", notice);
        Assert.Contains("R1: la protoboard no tiene huecos libres", notice);
        Assert.DoesNotContain("llena", notice);
    }

    [Fact]
    public void Full_board_leaves_the_next_piece_loose_on_the_table_with_its_cable_from_the_pin()
    {
        var s = new EditorSession(Real, new Assembly { Layout3D = { Board = BreadboardKind.Points400 } });
        var views = s.Views;
        var placed = new List<string>();
        string? loose = null;
        for (var i = 0; i < 40 && loose is null; i++)
        {
            var r = views.AddComponent("Resistencia_330");
            if (views.Layout.PlacementOf(r)!.Anchor is null) loose = r;
            else placed.Add(r);
        }

        Assert.NotNull(loose);
        Assert.InRange(placed.Count, 10, 39);
        // Ya no queda «sin sitio»: lo que no cabe espera en la mesa, fuera de la placa y sin pisar nada.
        Assert.Empty(s.Unplaced);
        Assert.Null(s.UnplacedNotice);
        Assert.False(OverlapsFloor(views.Layout.NewBoard()!.Boards[0].Bounds, Box(views, loose)));
        AssertNoOverlap(views);
        // Se cablea desde el pin, que no tiene hueco, y el cable sale de donde el pin está: por arriba de la pata, que la punta queda bajo el cuerpo.
        views.Connect(P(loose, "1"), P(placed[0], "2"));
        var wire = Assert.Single(views.Layout.Wires);
        Assert.Equal(P(loose, "1"), wire.A.Pin);
        Assert.Equal(AutoPlace3D.LoosePinTop(views.Layout.PlacementOf(loose)!, Def(views, loose), Def(views, loose).Pin("1")), AutoPlace3D.Route(wire, views.Circuit, views.Layout, views.Catalog)!.Start);
        // Aunque luego haya sitio se queda donde está: se clava a mano, con el fantasma.
        var freed = views.Layout.PlacementOf(placed[1])!;
        views.RemoveComponent(placed[1]);
        Assert.Null(views.Layout.PlacementOf(loose)!.Anchor);
        s.ViewsChanged();
        Assert.True(s.BeginMove(loose));
        for (var turn = 0; turn < (int)(freed.RotationDegrees / 90); turn++) s.Rotate();
        var over = StudentTestSupport.Over(s.Board, freed.Anchor!.Value);
        s.MoveCursor(over);
        s.Click(over);
        Assert.Equal(freed.Anchor, views.Layout.PlacementOf(loose)!.Anchor);
        Assert.Single(views.Circuit.Wires);
        AssertNoOverlap(views);
        AssertNoDuplicateWires(views);
    }

    [Fact]
    public void Pieces_that_do_not_fit_wait_on_the_table_and_are_plugged_by_hand_as_one_undo_step()
    {
        // En la 400, un ESP32 clavado a mano en las columnas 1-15 deja 15 columnas libres, pero su caja de 52 mm las invade: los del esquema van a la mesa.
        var s = new EditorSession(Real, new Assembly { Layout3D = { Board = BreadboardKind.Points400 } });
        var u1 = s.Views.AddComponent("ESP32_DevKit_30P", anchor3D: new Hole("j", 15));
        var u2 = s.Views.AddComponent("ESP32_DevKit_30P");
        var u3 = s.Views.AddComponent("ESP32_DevKit_30P");
        Assert.Empty(s.Unplaced);
        Assert.NotNull(s.Views.Layout.PlacementOf(u1)!.Anchor);
        Assert.All(new[] { u2, u3 }, u => Assert.Null(s.Views.Layout.PlacementOf(u)!.Anchor));
        var board = s.Views.Layout.NewBoard()!.Boards[0].Bounds;
        Assert.False(OverlapsFloor(Box(s.Views, u2), Box(s.Views, u3)));
        Assert.All(new[] { u2, u3 }, u => Assert.False(OverlapsFloor(board, Box(s.Views, u))));

        Assert.True(s.BeginMove(u2));
        Assert.Equal((EditorMode.Move, u2), (s.Mode, s.Moving));
        // A mano solo cuentan las patas: la otra mitad de la 400 vale aunque las cajas se toquen.
        var target = new Hole("j", 30);
        var ray = new Ray((s.Board.Position(target) + new Vector3(0, 0.1f, 0)).ToNumerics(), new System.Numerics.Vector3(0, -1, 0));
        Assert.True(s.MoveCursor(ray));
        Assert.Contains(s.Instances(), i => i.Ghost && i.Reference == u2);
        s.Click(ray);

        Assert.Equal(target, s.Views.Layout.PlacementOf(u2)!.Anchor);
        Assert.Equal($"mover {u2}", s.Views.History.UndoLabel);
        Assert.False(s.BeginMove("R9"));
        s.Undo();
        Assert.Null(s.Views.Layout.PlacementOf(u2)!.Anchor);
    }

    [Fact]
    public void Schematic_piece_never_shares_a_strip_with_a_hand_placed_one()
    {
        var views = new CircuitViews(Real);
        var r = views.AddComponent("Resistencia_330", anchor3D: new Hole("a", 32));
        var led = views.AddComponent("LED_5mm_Rojo", anchor3D: new Hole("d", 30));
        var led2 = views.AddComponent("LED_5mm_Rojo");
        var r2 = views.AddComponent("Resistencia_330");
        Assert.Empty(views.Circuit.Wires);
        AssertNoOverlap(views);
        Assert.All(new[] { led2, r2 }, x => Assert.NotNull(views.Layout.PlacementOf(x)!.Anchor));
        // Ambas sin repetirse: una sola Placement por pieza aunque se vuelva a sincronizar.
        AutoPlace3D.Fill(views.Circuit, views.Layout, views.Catalog);
        Assert.Equal(4, views.Layout.Placements.Count);
        Assert.Equal(new[] { led, led2, r, r2 }.Order(), views.Layout.Placements.Select(p => p.Reference).Order());
    }

    [Fact]
    public void Fill_drops_repeated_and_orphan_placements_and_keeps_one_wire_per_connection()
    {
        var views = new CircuitViews(Real);
        var r = views.AddComponent("Resistencia_330");
        var led = views.AddComponent("LED_5mm_Rojo");
        var w = views.Connect(P(r, "2"), P(led, "A"));
        var layout = views.Layout;
        layout.Placements.Add(layout.PlacementOf(r)! with { Anchor = new Hole("a", 1), Position = Vector3.Zero });
        layout.Placements.Add(new Placement("R9", Vector3.Zero));
        layout.Wires.Add(layout.Wires[0] with { Id = "c99" });

        AutoPlace3D.Fill(views.Circuit, layout, views.Catalog);

        Assert.Equal(2, layout.Placements.Count);
        Assert.Equal(new Hole("a", 1), layout.PlacementOf(r)!.Anchor);
        // El cable repetido a mano no se duplica otra vez: Fill no añade un tercero.
        Assert.Equal(2, layout.Wires.Count(x => x.CircuitWireId == w.Id));
    }

    [Fact]
    public void Removing_a_schematic_piece_removes_the_3d_wires_born_from_its_connections()
    {
        var views = new CircuitViews(Real);
        var r = views.AddComponent("Resistencia_330");
        var led = views.AddComponent("LED_5mm_Rojo");
        views.Connect(P(r, "2"), P(led, "A"));
        views.Connect3D(Terminal.Of(new Hole("a", 1)), Terminal.Of(new Hole("a", 10)), "negro");
        Assert.Equal(2, views.Layout.Wires.Count);

        views.RemoveComponent(led);

        var left = Assert.Single(views.Layout.Wires);
        Assert.Null(left.CircuitWireId);
        Assert.Equal(new Hole("a", 10), left.B.Hole);
        views.Undo();
        Assert.Equal(2, views.Layout.Wires.Count);
    }

    [Fact]
    public void Pieces_without_footprint_sit_beside_the_board_without_stacking()
    {
        var views = new CircuitViews(Real);
        var a = views.AddComponent("Fuente_12V_5A");
        var b = views.AddComponent("Fuente_12V_5A");
        var pa = views.Layout.PlacementOf(a)!;
        var pb = views.Layout.PlacementOf(b)!;
        Assert.Null(pa.Anchor);
        Assert.Null(pb.Anchor);
        Assert.False(AutoPlace3D.BoxOf(Real.Get("Fuente_12V_5A"), pa)!.Value.Intersects(AutoPlace3D.BoxOf(Real.Get("Fuente_12V_5A"), pb)!.Value));
        views.RemoveComponent(a);
        var c = views.AddComponent("Fuente_12V_5A");
        Assert.NotEqual(pb.Position, views.Layout.PlacementOf(c)!.Position);
    }

    [Fact]
    public void Boxes_intersect_only_when_they_share_volume()
    {
        var a = new Aabb(new Vector3(0, 0, 0), new Vector3(1, 1, 1));
        Assert.True(a.Intersects(new Aabb(new Vector3(0.5f, 0.5f, 0.5f), new Vector3(2, 2, 2))));
        Assert.False(a.Intersects(new Aabb(new Vector3(1, 0, 0), new Vector3(2, 1, 1))));
        Assert.False(a.Intersects(new Aabb(new Vector3(0, 0, 1.5f), new Vector3(1, 1, 2))));
    }
}
