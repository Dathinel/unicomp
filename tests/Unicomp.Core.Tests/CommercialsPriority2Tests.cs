// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json.Nodes;
using Unicomp.Core.Catalog;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

/// <summary>Comerciales de la prioridad 2 y 3 (DIN 7985, DIN 916, DIN 985, separadores, chumacera, resorte, acoples) y el bloque mechanical de componentes\mecanica (ronda M2.5).</summary>
public class CommercialsPriority2Tests
{
    [Fact]
    public void Priority_2_tables_have_every_size_with_its_source()
    {
        var c = MechanicsLibraryTests.Commercials();
        var pan = c.Bolts.Single(b => b.Standard == "DIN 7985");
        Assert.Equal(BoltHead.Pan, pan.Head);
        Assert.Equal(["M2", "M2.5", "M3", "M4", "M5", "M6"], pan.Sizes.Select(s => s.Size));
        Assert.Equal((6.0, 2.4), (pan.Sizes.Single(s => s.Size == "M3").HeadDiameter!.Value, pan.Sizes.Single(s => s.Size == "M3").HeadHeight));
        var set = c.Bolts.Single(b => b.Standard == "DIN 916");
        Assert.Equal(BoltHead.SetScrew, set.Head);
        Assert.Equal(["M3", "M4", "M5", "M6"], set.Sizes.Select(s => s.Size));
        Assert.NotNull(c.LockNuts);
        Assert.Equal(["M3", "M4", "M5", "M6", "M8"], c.LockNuts.Sizes.Select(s => s.Size));
        // La autoblocante es más alta que la normal de su talla (lleva el anillo de nailon).
        Assert.All(c.LockNuts.Sizes, n => Assert.True(n.Height > c.Nuts.Sizes.Single(x => x.Size == n.Size).Height, n.Size));
        Assert.Equal([10.0, 12, 15, 20, 25, 30], c.Standoffs!.Sizes.Where(s => s.Size == "M3" && !s.Male).Select(s => s.Length));
        Assert.All(c.Bolts.SelectMany(b => b.Sizes), s => Assert.Equal(s.Lengths.Order(), s.Lengths));
        Assert.All(c.Bolts, b => Assert.Contains("https://", b.Source, StringComparison.Ordinal));
        Assert.Contains("https://", c.LockNuts.Source, StringComparison.Ordinal);
        Assert.Contains("https://", c.Standoffs.Source, StringComparison.Ordinal);
        Assert.All(c.Items, i => Assert.False(string.IsNullOrWhiteSpace(i.Source), i.Id));
        var materials = MechanicsLibraryTests.Materials();
        Assert.All(c.Items.Select(i => i.MaterialId).Append(c.LockNuts.MaterialId).Append(c.Standoffs.MaterialId).Concat(c.Bolts.Select(b => b.MaterialId)), id => Assert.NotNull(materials.Find(id)));
        // Los rodamientos de la prioridad 2 (625 y 688) ya están, con su fuente.
        Assert.Contains(c.Bearings, b => b.Designation == "625-2Z");
        Assert.Contains(c.Bearings, b => b.Designation == "688-2Z");
    }

    [Theory]
    [InlineData("DIN7985-M3x8")]
    [InlineData("DIN916-M3x6")]
    [InlineData("DIN985-M3")]
    [InlineData("M3x10-HH")]
    [InlineData("M3x20-MH")]
    [InlineData("KFL08")]
    [InlineData("resorte-15x38")]
    [InlineData("acople-flexible-5x8")]
    public void Priority_2_and_3_meshes_are_closed(string id)
    {
        var mesh = CommercialMesh.Build(MechanicsLibraryTests.Commercials(), id);
        var soup = new List<float>();
        for (int i = 0; i < mesh.Indices.Count; i++)
        {
            var p = mesh.Positions[(int)mesh.Indices[i]] * 1000;
            soup.AddRange([p.X, p.Y, p.Z]);
        }

        var part = PartMesh.FromSoup([.. soup]);
        Assert.Equal(0, part.OpenEdges);
        Assert.True(part.Volume > 0, id);
    }

    [Theory]
    [InlineData("DIN7985-M3x8", "Tornillo DIN 7985 M3 × 8, 4.8")]
    [InlineData("DIN916-M3x6", "Prisionero DIN 916 M3 × 6, 4.8")]
    [InlineData("DIN985-M4", "Tuerca autoblocante DIN 985 M4")]
    [InlineData("M3x30-HH", "Separador hexagonal de latón M3 × 30, hembra-hembra")]
    [InlineData("KFL08", "Chumacera de brida KFL08 (eje Ø 8)")]
    public void Purchase_designations_and_masses(string id, string text)
    {
        var c = MechanicsLibraryTests.Commercials();
        Assert.Equal(text, MechanicsBom.Designation(c, id));
        Assert.True(MechanicsBom.CommercialMass(c, id) is > 0 and < 100, id);
    }

    /// <summary>Separador M3 × 10 de latón: (hexágono de 5,5 − agujero de 3) × 10 × 8,5 g/cm³ ≈ 1,6 g.</summary>
    [Fact]
    public void Standoff_mass_is_its_brass_volume()
    {
        double v = (Math.Sqrt(3) / 2 * 5.5 * 5.5 - Math.PI / 4 * 9) * 10;
        Assert.Equal(v * 8.5e-3, MechanicsBom.CommercialMass(MechanicsLibraryTests.Commercials(), "M3x10-HH")!.Value, 9);
    }

    /// <summary>Cada pieza de mecanica-biblioteca.json que es comercial apunta a una fila que existe en comerciales.json.</summary>
    [Fact]
    public void Library_mechanical_blocks_point_to_existing_commercials()
    {
        var c = MechanicsLibraryTests.Commercials();
        var json = JsonNode.Parse(File.ReadAllText(MechanicsLibraryTests.BuildFile("mecanica-biblioteca.json")))!.AsObject();
        int n = 0;
        foreach (var (name, node) in json)
        {
            if (name == "_") continue;
            var kind = Enum.Parse<MechanicalKind>((string)node!["kind"]!);
            if (node["commercialId"] is { } id)
            {
                string s = (string)id!;
                Assert.True(c.Bearings.Any(b => b.Designation == s) || c.Items.Any(i => i.Id == s) || c.Standoffs!.Sizes.Any(x => x.Designation == s), $"{name}: {s}");
                Assert.Equal(MechanicalKind.Commercial, kind);
                n++;
            }

            if (node["materialId"] is { } m) Assert.NotNull(MechanicsLibraryTests.Materials().Find((string)m!));
        }

        Assert.True(n >= 7, $"{n} comerciales con fila");
    }

    /// <summary>El catálogo exportado (dist\biblioteca, si se corrió exportar-biblioteca.py) trae el bloque de cada pieza de mecánica.</summary>
    [Fact]
    public void Exported_catalog_carries_the_mechanical_block_of_componentes_mecanica()
    {
        string path = Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "dist", "biblioteca", "catalogo.json");
        if (!File.Exists(path)) return;
        var catalog = CatalogJson.ReadFile(path);
        var mech = catalog.Components.Where(x => x.Category.StartsWith("mecanica", StringComparison.Ordinal)).ToList();
        Assert.True(mech.Count >= 62, $"{mech.Count} piezas de mecánica");
        Assert.All(mech, x => Assert.NotNull(x.Mechanical));
        Assert.Equal(("608-2Z", MechanicalKind.Commercial, 13.0), (catalog.Get("Cojinete_608").Mechanical!.CommercialId, catalog.Get("Cojinete_608").Mechanical!.Kind, catalog.Get("Cojinete_608").Mechanical!.MassGrams!.Value));
        Assert.Equal("KFL08", catalog.Get("Chumacera_KFL08").Mechanical!.CommercialId);
        Assert.Equal("Fdm", catalog.Get("Tubo_monedas").Mechanical!.Process);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "mecanica", "linea_vasos", "Resorte_compresion_15x38.glb")));
    }
}
