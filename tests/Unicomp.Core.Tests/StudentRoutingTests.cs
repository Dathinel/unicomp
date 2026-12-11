// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Schematic;

namespace Unicomp.Core.Tests;

public class StudentRoutingTests
{
    public static IEnumerable<object[]> RouteCases()
    {
        foreach (string file in new[] { "led-basico.json", "led-con-pulsador.json", "divisor-con-potenciometro.json", "esp32-fc51.json" })
            foreach (var shape in new[] { WireShape.Arc, WireShape.Bridge, WireShape.Straight }) yield return [file, shape];
    }

    [Theory]
    [MemberData(nameof(RouteCases))]
    public void Every_example_wire_stays_above_the_board_and_outside_unrelated_components(string file, WireShape shape)
    {
        var session = StudentTestSupport.CompleteGuide(file);
        using var live = session.Live;
        var views = session.Views;
        Assert.NotEmpty(views.Layout.Wires);
        foreach (var id in views.Layout.Wires.Select(w => w.Id).ToArray()) views.SetWireShape(id, shape);
        foreach (var wire in views.Layout.Wires)
        {
            var route = AutoPlace3D.Route(wire, views.Circuit, views.Layout, views.Catalog);
            Assert.NotNull(route);
            // Un Arco que nace pegado a una pieza alta (el hueco junto al LED) sale como poligonal que sube y cruza por encima.
            Assert.True(route.Shape == shape || (shape == WireShape.Arc && route.Shape == WireShape.Straight), $"{file}, {wire.Id}: {route.Shape}.");
            Assert.True(float.IsFinite(route.Length) && route.Length > 0);
            var obstacles = views.Layout.Placements.Where(p => p.Reference != wire.A.Pin?.Component && p.Reference != wire.B.Pin?.Component)
                .Select(p => (p.Reference, Box: AutoPlace3D.BoxOf(views.Catalog.Get(views.Circuit.Component(p.Reference).DefinitionId), p))).Where(p => p.Box is not null).ToArray();
            for (int sample = 0; sample <= 512; sample++)
            {
                var point = route.At(sample / 512f);
                Assert.True(float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z));
                Assert.True(point.Y >= -1e-6f, $"{file}, {wire.Id}, {shape}, muestra {sample}: y={point.Y}.");
                foreach (var obstacle in obstacles)
                    Assert.False(Inside(obstacle.Box!.Value, point), $"{file}, {wire.Id}, {shape}, muestra {sample}: atraviesa {obstacle.Reference} en {point}.");
            }
            Assert.True((session.TerminalPosition(wire.A)!.Value - route.At(0).ToNumerics()).Length() < 1e-5f);
            Assert.True((session.TerminalPosition(wire.B)!.Value - route.At(1).ToNumerics()).Length() < 1e-5f);
        }
    }

    private static bool Inside(Aabb box, Vector3 point) =>
        point.X > box.Min.X + 1e-6f && point.X < box.Max.X - 1e-6f && point.Y > box.Min.Y + 1e-6f && point.Y < box.Max.Y - 1e-6f && point.Z > box.Min.Z + 1e-6f && point.Z < box.Max.Z - 1e-6f;

    [Theory]
    [InlineData("led-basico.json")]
    [InlineData("led-con-pulsador.json")]
    [InlineData("divisor-con-potenciometro.json")]
    [InlineData("esp32-fc51.json")]
    public void Arranging_an_overlapped_example_draws_every_connection_without_overlaps(string file)
    {
        var session = StudentTestSupport.CompleteGuide(file);
        using var live = session.Live;
        var views = session.Views;
        var components = views.Circuit.Components.ToArray();
        var connections = views.Circuit.Wires.ToArray();
        foreach (var component in components) views.MoveSymbol(component.Reference, new Point2(0, 0));
        Assert.NotEmpty(AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog).Symbols);
        Assert.True(session.Schematic.Arrange() > 0);
        session.Settle();
        var overlaps = AutoLayoutSchematic.Overlaps(views.Circuit, views.Schematic, views.Catalog);
        Assert.Empty(overlaps.Symbols);
        Assert.Empty(overlaps.Wires);
        Assert.Empty(views.PendingConnections());
        Assert.Equal(connections.Select(w => w.Id).Order(), views.Schematic.Wires.Select(w => w.WireId).Order());
        Assert.Equal(components, views.Circuit.Components);
        Assert.Equal(connections, views.Circuit.Wires);
        Assert.Equal(0, session.Schematic.Arrange());
    }
}
