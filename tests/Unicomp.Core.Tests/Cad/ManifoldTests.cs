// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;

namespace Unicomp.Core.Tests.Cad;

/// <summary>Manifold por manifoldc (diseno-cad.md C0.5): unir, restar y reparar, con dos STL de las monedas.</summary>
public class ManifoldTests
{
    private static string Coin(string name) => Path.Combine(AppContext.BaseDirectory, "Datos", "monedas", name);

    private static MeshSolid Load(string name)
    {
        var (positions, triangles) = StlReader.Read(Coin(name));
        return MeshSolid.FromTriangles(positions, triangles);
    }

    private static (double X, double Y, double Z) Center(MeshSolid solid)
    {
        float[] p = solid.ToTriangles().Positions;
        double Mid(int axis)
        {
            double min = double.MaxValue, max = double.MinValue;
            for (int i = axis; i < p.Length; i += 3) { min = Math.Min(min, p[i]); max = Math.Max(max, p[i]); }
            return (min + max) / 2;
        }
        return (Mid(0), Mid(1), Mid(2));
    }

    /// <summary>Estanca: cada arista la comparten exactamente dos triángulos, una vez en cada sentido.</summary>
    private static void AssertWatertight(MeshSolid solid)
    {
        Assert.Equal(MeshStatus.Ok, solid.Status);
        Assert.False(solid.IsEmpty);
        uint[] t = solid.ToTriangles().Triangles;
        var directed = new HashSet<(uint, uint)>();
        for (int i = 0; i < t.Length; i += 3)
            for (int k = 0; k < 3; k++)
                Assert.True(directed.Add((t[i + k], t[i + (k + 1) % 3])), "arista repetida en el mismo sentido");
        Assert.All(directed, e => Assert.Contains((e.Item2, e.Item1), directed));
    }

    [ManifoldFact]
    public void DosPiezasDeLasMonedas_UnionYRestaEstancas()
    {
        using MeshSolid guide = Load("mon_guia_m.stl");
        using MeshSolid plate = Load("mon_platina_e1.stl");
        AssertWatertight(guide);
        AssertWatertight(plate);

        // La platina se lleva al centro de la guía para que se solapen.
        var (gx, gy, gz) = Center(guide);
        var (px, py, pz) = Center(plate);
        using MeshSolid moved = plate.Translate(gx - px, gy - py, gz - pz);
        using MeshSolid union = guide.Union(moved);
        using MeshSolid difference = guide.Difference(moved);
        using MeshSolid common = guide.Intersection(moved);
        AssertWatertight(union);
        AssertWatertight(difference);

        Assert.True(common.Volume > 1, "las piezas no se solapan: la prueba no prueba nada");
        Assert.Equal(guide.Volume + plate.Volume - common.Volume, union.Volume, guide.Volume * 1e-5);
        Assert.Equal(guide.Volume - common.Volume, difference.Volume, guide.Volume * 1e-5);
    }

    [ManifoldFact]
    public void SopaDeTriangulos_SeReparaYUnaMallaAbiertaSeDetecta()
    {
        // Un cubo de 10 como 12 triángulos sueltos (36 vértices): fundir los vértices lo deja estanco.
        float[][] corners = [[0, 0, 0], [10, 0, 0], [10, 10, 0], [0, 10, 0], [0, 0, 10], [10, 0, 10], [10, 10, 10], [0, 10, 10]];
        int[] faces = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        float[] soup = faces.SelectMany(i => corners[i]).ToArray();
        uint[] order = Enumerable.Range(0, faces.Length).Select(i => (uint)i).ToArray();

        using MeshSolid cube = MeshSolid.FromTriangles(soup, order);
        AssertWatertight(cube);
        Assert.Equal(1000, cube.Volume, 6);
        Assert.Equal(0, cube.Genus);

        using MeshSolid open = MeshSolid.FromTriangles(soup.AsSpan(0, soup.Length - 9), order.AsSpan(0, order.Length - 3));
        Assert.Equal(MeshStatus.NotManifold, open.Status);
    }

    [Fact]
    public void LectorStl_BinarioYAscii()
    {
        var (positions, triangles) = StlReader.Read(Coin("mon_guia_m.stl"));
        Assert.Equal((25084 - 84) / 50 * 9, positions.Length);
        Assert.Equal(positions.Length / 3, triangles.Length);

        string ascii = "solid t\nfacet normal 0 0 1\nouter loop\nvertex 0 0 0\nvertex 1 0 0\nvertex 0 1.5e0 0\nendloop\nendfacet\nendsolid t\n";
        var (p, t) = StlReader.Parse(System.Text.Encoding.ASCII.GetBytes(ascii));
        Assert.Equal([0f, 0, 0, 1, 0, 0, 0, 1.5f, 0], p);
        Assert.Equal([0u, 1, 2], t);
        Assert.Throws<InvalidDataException>(() => StlReader.Parse([1, 2, 3]));
    }
}
