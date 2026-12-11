// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad;
using Unicomp.Core.Catalog;
using Unicomp.Core.Circuit;
using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;

namespace Unicomp.Core.Tests.Cad;

public sealed class EnclosurePlanTests
{
    [Fact]
    public void USB_sigue_cinco_mm_y_perder_U1_bloquea_sin_escribir_el_circuito()
    {
        var (circuit, layout, catalog) = Station();
        var spec = new EnclosureSpec(new Aabb(new(-.02f, -.005f, -.02f), new(.02f, .04f, .02f)), ["U1"]);
        var first = EnclosurePlanner.Plan(spec, circuit, layout, catalog);
        var usb = Assert.Single(first.Operations, o => o.Origin == "U1/usb");
        layout.Place(new("U1", new(0, .005f, 0)));
        var moved = EnclosurePlanner.Plan(spec, circuit, layout, catalog, first);
        Assert.Equal(5, moved.Operations.Single(o => o.Origin == "U1/usb").Position.Z - usb.Position.Z, 4);
        Assert.NotEqual(first.Fingerprint, moved.Fingerprint);
        Assert.Single(circuit.Components);
        circuit.Remove("U1");
        var lost = EnclosurePlanner.Plan(spec, circuit, layout, catalog, moved);
        Assert.True(lost.Blocks);
        Assert.Contains(lost.Operations, o => o.Origin == "U1/usb" && o.Error != null);
    }

    [Fact]
    public void Puerto_lejos_de_pared_queda_en_rojo_y_la_clavija_cabe()
    {
        var (circuit, layout, catalog) = Station();
        var spec = new EnclosureSpec(new Aabb(new(-.02f, -.005f, -.02f), new(.02f, .04f, .02f)), ["U1"]);
        var plan = EnclosurePlanner.Plan(spec, circuit, layout, catalog);
        var usb = Assert.Single(plan.Operations, o => o.Kind == "port");
        Assert.Equal(12.6, usb.Width, 8);
        Assert.Null(usb.Error);
        layout.Place(new("U1", new(-.04f, 0, 0)));
        Assert.True(EnclosurePlanner.Plan(spec, circuit, layout, catalog, plan).Blocks);
    }

    internal static (Circuit.Circuit Circuit, Layout3D.Layout3D Layout, ComponentCatalog Catalog) Station()
    {
        var c = new Circuit.Circuit { Components = [new("U1", "NodeMCU")] };
        var l = new Layout3D.Layout3D { Placements = [new("U1", Vector3.Zero)] };
        var d = new ComponentDefinition("NodeMCU", "NodeMCU", "micros", "U", [], new(ElectricalModel.None), new(SymbolKind.Module))
        {
            Ports = [new("usb", "usb-micro", "rect", 8, 3.2, .8, new(.01f, .01f, 0), new(1, 0, 0), [12, 7])],
            MountingHoles = [new("M1", 3.2, Vector3.Zero, Vector3.Up, 6)],
        };
        return (c, l, new(3, [d]));
    }
}
