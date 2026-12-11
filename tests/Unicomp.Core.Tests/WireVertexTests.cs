// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Geometry;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Serialization;
using Unicomp.Core.Sync;

namespace Unicomp.Core.Tests;

/// <summary>D3: vértices interiores del cable 3D arrastrables y persistidos; «Enderezar» los borra.</summary>
public class WireVertexTests
{
    private static LayoutWire Wire(CircuitViews views, string id) => views.Layout.Wires.First(w => w.Id == id);

    private static WireRoute Route(CircuitViews views, string id) =>
        AutoPlace3D.Route(Wire(views, id), views.Circuit, views.Layout, views.Catalog)!;

    [Fact]
    public void Ruta_Con_2_Puntos_Sobrevive_Guardar_Y_Recargar()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var w = views.Layout.AddWire(Terminal.Of(new Hole("c", 20)), Terminal.Of(new Hole("c", 40)), "rojo");
        var free = new List<Vector3> { new(0.010f, 0.020f, 0f), new(0.030f, 0.020f, 0f) };
        views.SetWireRoutePoints(w.Id, free);

        // La ruta resuelta mete los 2 vértices entre los extremos vivos de los terminales.
        var route = Route(views, w.Id);
        Assert.Equal(4, route.Points.Count);
        Assert.Equal(free[0], route.Points[1]);
        Assert.Equal(free[1], route.Points[2]);

        // Terminado D3: la ruta de 2 puntos se guarda en el .unicomp y vuelve al abrir.
        using var file = new MemoryStream();
        UnicompFile.Save(file, views.Assembly, null);
        file.Position = 0;
        var back = UnicompFile.Load(file);
        var wire = Assert.Single(back.Layout3D.Wires);
        Assert.Equal(free, wire.Points);
    }

    [Fact]
    public void Arco_Con_2_Controles_Sigue_Bezier_Otro_Conteo_Pasa_A_Poligonal()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var w = views.Layout.AddWire(Terminal.Of(new Hole("e", 10)), Terminal.Of(new Hole("e", 50)), shape: WireShape.Arc);

        views.SetWireRoutePoints(w.Id, [new Vector3(0.01f, 0.03f, 0), new Vector3(0.04f, 0.03f, 0)]);
        Assert.Equal(WireShape.Arc, Route(views, w.Id).Shape);

        views.SetWireRoutePoints(w.Id, [new Vector3(0.01f, 0.03f, 0), new Vector3(0.02f, 0.03f, 0), new Vector3(0.04f, 0.03f, 0)]);
        var route = Route(views, w.Id);
        Assert.Equal(WireShape.Straight, route.Shape);
        Assert.Equal(5, route.Points.Count);
    }

    [Fact]
    public void Enderezar_Borra_Los_Vertices_Y_Vuelve_Al_Trazado_Calculado()
    {
        var views = new CircuitViews(TestCatalog.Create());
        var w = views.Layout.AddWire(Terminal.Of(new Hole("c", 20)), Terminal.Of(new Hole("c", 40)));
        views.SetWireRoutePoints(w.Id, [new Vector3(0.01f, 0.02f, 0), new Vector3(0.03f, 0.02f, 0)]);
        Assert.NotNull(Wire(views, w.Id).Points);

        views.StraightenWire(w.Id);
        Assert.Null(Wire(views, w.Id).Points);

        // Deshacer devuelve la ruta arrastrada; rehacer la endereza otra vez.
        views.History.Undo();
        Assert.NotNull(Wire(views, w.Id).Points);
        views.History.Redo();
        Assert.Null(Wire(views, w.Id).Points);
    }
}
