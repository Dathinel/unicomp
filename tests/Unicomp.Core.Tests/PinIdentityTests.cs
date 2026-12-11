// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Circuit;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>Un pin es el mismo por su nombre o por un alias («D1.anodo» = «D1.A») en las redes físicas, en el extremo libre de un cable y en los nodos del Circuit.</summary>
public class PinIdentityTests
{
    private static PinRef P(string reference, string pin) => new(reference, pin);

    [Fact]
    public void Identity_maps_an_alias_to_the_catalog_name_and_leaves_the_rest_alone()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        var identity = new PinIdentity(views.Circuit, views.Catalog);
        Assert.Equal(P(led, "A"), identity.Of(P(led, "anodo")));
        Assert.Equal(P(led, "A"), identity.Of(P(led, "A")));
        Assert.Equal(P(led, "nada"), identity.Of(P(led, "nada")));
        Assert.Equal(P("X9", "anodo"), identity.Of(P("X9", "anodo")));
    }

    /// <summary>Montaje escrito a mano: el cable lógico nombra el pin por su alias.</summary>
    private static CircuitViews HandWritten(out string r, out string led)
    {
        var views = new CircuitViews(TestCatalog.Create());
        r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 1));
        led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        views.Circuit.Connect(P(r, "2"), P(led, "anodo"));
        return views;
    }

    [Fact]
    public void A_logical_wire_to_an_alias_is_joined_physically_at_the_strip_of_the_real_pin()
    {
        var views = HandWritten(out var r, out var led);

        AutoPlace3D.Fill(views.Circuit, views.Layout, views.Catalog);

        var wire = Assert.Single(views.Layout.Wires);
        // El LED tiene A en la columna 21: el cable acaba en un hueco de esa tira, no colgando de un pin «anodo» que el 3D no conoce.
        Assert.Equal(21, wire.B.Hole?.Column);
        var physical = AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog);
        Assert.True(physical.Connected(P(r, "2"), P(led, "A")));
        Assert.True(physical.Connected(P(r, "2"), P(led, "anodo")));
        Assert.Contains(P(led, "A"), physical.PinsOf(wire.A));
        Assert.DoesNotContain(P(led, "anodo"), physical.PinsOf(wire.A));
        // Otra pasada no tiende un segundo cable: la conexión ya existe.
        AutoPlace3D.Fill(views.Circuit, views.Layout, views.Catalog);
        Assert.Single(views.Layout.Wires);
    }

    [Fact]
    public void A_3d_edit_keeps_the_alias_connection_and_does_not_duplicate_it()
    {
        var views = HandWritten(out var r, out var led);
        AutoPlace3D.Fill(views.Circuit, views.Layout, views.Catalog);

        views.Connect3D(Terminal.Of(new Hole("a", 40)), Terminal.Of(new Hole("a", 50)));

        var logical = Assert.Single(views.Circuit.Wires);
        Assert.Equal(P(led, "anodo"), logical.B);
        Assert.Equal(2, views.Layout.Wires.Count);
        Assert.True(AutoPlace3D.Nets(views.Circuit, views.Layout, views.Catalog).Connected(P(r, "2"), P(led, "A")));
    }

    [Fact]
    public void Connecting_from_the_schematic_by_alias_stores_the_catalog_name()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 1));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));

        var wire = views.Connect(P(r, "2"), P(led, "anodo"));

        Assert.Equal(P(led, "A"), wire.B);
        Assert.Equal(21, Assert.Single(views.Layout.Wires).B.Hole?.Column);
        StudentTestSupport.AssertConsistent(views);
    }

    [Fact]
    public void A_3d_cable_to_an_alias_pin_reaches_the_pieces_of_its_strip()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var r = views.AddComponent("resistencia_330", anchor3D: new Hole("c", 1));
        var led = views.AddComponent("led_5mm_rojo", anchor3D: new Hole("c", 20));
        var other = views.AddComponent("resistencia_330", anchor3D: new Hole("a", 21));

        views.Connect3D(Terminal.Of(P(r, "2")), Terminal.Of(P(led, "anodo")));

        // La pata 1 de la otra resistencia comparte la tira de A: el cable al alias la une también.
        var nodes = CircuitAnalysis.Nodes(views.Circuit, views.Catalog);
        Assert.Equal(nodes.Node(P(r, "2")), nodes.Node(P(other, "1")));
        Assert.Equal(nodes.Node(P(led, "anodo")), nodes.Node(P(led, "A")));
        StudentTestSupport.AssertConsistent(views);
    }
}
