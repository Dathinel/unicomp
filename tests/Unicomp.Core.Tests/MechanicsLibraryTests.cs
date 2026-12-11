// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Vector3 = System.Numerics.Vector3;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

/// <summary>build\materiales.json y build\comerciales.json (diseno-mecanica.md §3 y §4, ronda M0) y la malla de los comerciales.</summary>
public class MechanicsLibraryTests
{
    internal static string BuildFile(string name)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "build", "electrico.json"))) root = root.Parent;
        Assert.NotNull(root);
        return Path.Combine(root.FullName, "build", name);
    }

    internal static MaterialLibrary Materials() => MechanicsLibraryJson.ReadMaterials(File.ReadAllText(BuildFile("materiales.json")));

    internal static CommercialLibrary Commercials() => MechanicsLibraryJson.ReadCommercials(File.ReadAllText(BuildFile("comerciales.json")));

    private static bool HasSource(string source) => source.Contains("https://", StringComparison.Ordinal) || source.StartsWith("medido", StringComparison.Ordinal);

    [Fact]
    public void MaterialsJson_loads_every_row_of_the_design_with_a_source()
    {
        var lib = Materials();
        string[] design = ["pla-fdm", "petg-fdm", "abs-fdm", "mdf", "triplex", "carton-corrugado-c", "carton-paja", "cartulina", "pmma", "acero-1020-hr", "acero-100cr6", "acero-1045-cd",
            "al-6061-t6", "laton-c360", "pvc-presion", "bambu-pincho", "acero-8.8", "acero-4.8", "inox-a2-70",
            // Chapas de la ronda C5 (build\chapa.json).
            "aluminio-5052-h32", "aluminio-1050-h14", "acero-dc01", "inox-304", "laton-cuzn37",
            // Bandas y ruedas de la física (ronda F5).
            "goma-nbr"];
        Assert.Equal(design, lib.Materials.Select(m => m.Id));
        Assert.All(lib.Materials, m =>
        {
            Assert.True(HasSource(m.Source), $"{m.Id} sin URL ni «medido»");
            Assert.InRange(m.Density, 100, 9000);
            Assert.False(string.IsNullOrWhiteSpace(m.Name));
        });
        // Lo que decide el criterio de §5.1 tiene que estar: Sy en los dúctiles, Su (o Su entre capas) en los demás, salvo los de ensayo casero.
        Assert.All(lib.Materials.Where(m => m.Kind == MaterialKind.Ductile), m => Assert.NotNull(m.Sy));
        Assert.All(lib.Materials.Where(m => m.Kind != MaterialKind.Ductile && m.Confidence == Confidence.Datasheet), m => Assert.True(m.Su is not null || m.Sy is not null, m.Id));
        Assert.Equal(Confidence.Approximate, lib.Find("carton-paja")!.Confidence);
        Assert.Equal(1240, lib.Find("pla-fdm")!.Density);
        Assert.Equal(30, lib.Find("pla-fdm")!.SuZ);
    }

    /// <summary>Nivel 2 de esfuerzos (§5.2): toda fila con E lleva su coeficiente de Poisson; las de E null (cartón) no.</summary>
    [Fact]
    public void Every_material_with_E_has_a_Poisson_ratio()
    {
        Assert.All(Materials().Materials, m =>
        {
            if (m.E is null)
            {
                Assert.Null(m.Poisson);
            }
            else
            {
                Assert.NotNull(m.Poisson);
                Assert.InRange(m.Poisson!.Value, 0.2, 0.45);
            }
        });
    }

    [Fact]
    public void Project_materials_override_the_library_by_id()
    {
        var lib = Materials();
        var measured = new Material("carton-paja", "Cartón paja medido", MaterialKind.Brittle, 650, E: 1800, Confidence: Confidence.Datasheet, Source: "medido el 15-nov");
        var merged = lib.With([measured, new Material("mio", "Mío", MaterialKind.Brittle, 500)]);
        Assert.Equal(lib.Materials.Count + 1, merged.Materials.Count);
        Assert.Equal(1800, merged.Find("carton-paja")!.E);
        Assert.NotNull(merged.Find("mio"));
    }

    [Fact]
    public void CommercialsJson_has_every_size_of_priority_1_without_gaps()
    {
        var c = Commercials();
        string[] sizes = ["M2", "M2.5", "M3", "M4", "M5", "M6", "M8"];
        Assert.Equal(sizes, c.Threads.Rows.Select(r => r.Size));
        Assert.Equal(sizes, c.Nuts.Sizes.Select(s => s.Size));
        Assert.Equal(sizes, c.Washers.Sizes.Select(s => s.Size));
        Assert.Equal(sizes, c.Bolts.Single(b => b.Standard == "DIN 912").Sizes.Select(s => s.Size));
        Assert.Equal(["M3", "M4", "M5", "M6", "M8"], c.Bolts.Single(b => b.Standard == "DIN 933").Sizes.Select(s => s.Size));
        Assert.Contains(60.0, c.Bolts.Single(b => b.Standard == "DIN 933").Sizes.Single(s => s.Size == "M8").Lengths);
        Assert.Equal([6.0, 8, 10, 12, 16, 20, 25, 30], c.Bolts.Single(b => b.Standard == "DIN 912").Sizes.Single(s => s.Size == "M3").Lengths);
        Assert.All(c.Bolts.SelectMany(b => b.Sizes), s => Assert.Equal(s.Lengths.Order(), s.Lengths));
        Assert.All(c.Washers.Sizes, w => Assert.True(w.Inner > double.Parse(w.Size[1..], System.Globalization.CultureInfo.InvariantCulture) && w.Outer > w.Inner));
        Assert.Equal(["608-2Z", "623-2Z", "625-2Z", "688-2Z"], c.Bearings.Select(b => b.Designation));
        Assert.All(c.Bearings, b => Assert.True(HasSource(b.Source) && b.C > b.C0 && b.C0 > 0 && b.Outer > b.Bore, b.Designation));
        Assert.All(c.Magnets.Discs, d => Assert.True(HasSource(d.Source) && c.Magnets.Grades.Any(g => g.Grade == d.Grade)));
        Assert.All(c.Profiles, p => Assert.True(HasSource(p.Source) && Materials().Find(p.MaterialId) is not null, p.Id));
        Assert.All(c.Bolts.Select(b => b.MaterialId).Append(c.Nuts.MaterialId).Append(c.Washers.MaterialId), id => Assert.NotNull(Materials().Find(id)));
    }

    /// <summary>Libro: As = π/4·(d − 0,9382·P)² (ISO 898-1) y carga de prueba 8.8 = As × 580 MPa, al 1 %.</summary>
    [Fact]
    public void Thread_table_matches_the_iso_898_formulas()
    {
        foreach (var r in Commercials().Threads.Rows)
        {
            double area = Math.PI / 4 * Math.Pow(r.D - 0.9382 * r.Pitch, 2);
            Assert.True(Math.Abs(r.StressArea - area) / area < 0.01, $"{r.Size}: As {r.StressArea} frente a {area:0.00}");
            Assert.True(Math.Abs(r.ProofLoad88 - r.StressArea * 580) / r.ProofLoad88 < 0.01, $"{r.Size}: carga {r.ProofLoad88}");
        }
        Assert.Equal(21200, Commercials().Thread("M8").ProofLoad88);
    }

    /// <summary>Libro (§5.1): s0 = C0/P0; el 608 con P0 = 1,37 kN da 1; la masa de la ficha casa con la de un anillo de acero.</summary>
    [Fact]
    public void Bearing_data_gives_the_book_static_safety_and_a_plausible_mass()
    {
        var c = Commercials();
        Assert.Equal(1.0, c.Bearings.Single(b => b.Designation == "608-2Z").C0 / 1370, 6);
        foreach (var b in c.Bearings)
        {
            double ring = Math.PI / 4 * (b.Outer * b.Outer - b.Bore * b.Bore) * b.Width * 7.85e-3;
            Assert.InRange(b.MassGrams / ring, 0.5, 1.0);
        }
    }

    /// <summary>La masa del imán de la ficha casa con su volumen a 7,5 g/cm³ (NdFeB), al 10 %.</summary>
    [Fact]
    public void Magnet_mass_matches_its_volume()
    {
        foreach (var d in Commercials().Magnets.Discs)
        {
            double grams = Math.PI / 4 * d.Diameter * d.Diameter * d.Height * 7.5e-3;
            Assert.InRange(d.MassGrams / grams, 0.9, 1.1);
        }
    }

    private static double VolumeMm3(TriangleMesh mesh)
    {
        double v = 0;
        for (int i = 0; i < mesh.Indices.Count; i += 3)
        {
            var (a, b, c) = (mesh.Positions[(int)mesh.Indices[i]] * 1000, mesh.Positions[(int)mesh.Indices[i + 1]] * 1000, mesh.Positions[(int)mesh.Indices[i + 2]] * 1000);
            v += Vector3.Dot(a, Vector3.Cross(b, c)) / 6.0;
        }
        return v;
    }

    /// <summary>Cada arista la comparten exactamente dos triángulos en sentidos opuestos: cerrada y orientada.</summary>
    private static void AssertClosed(TriangleMesh mesh)
    {
        var edges = new Dictionary<(Vector3, Vector3), int>();
        for (int i = 0; i < mesh.Indices.Count; i += 3)
            for (int k = 0; k < 3; k++)
            {
                var a = Round(mesh.Positions[(int)mesh.Indices[i + k]]);
                var b = Round(mesh.Positions[(int)mesh.Indices[i + (k + 1) % 3]]);
                edges[(a, b)] = edges.GetValueOrDefault((a, b)) + 1;
            }
        Assert.All(edges, e => Assert.True(e.Value == 1 && edges.GetValueOrDefault((e.Key.Item2, e.Key.Item1)) == 1, $"arista {e.Key} abierta o repetida"));
        static Vector3 Round(Vector3 p) => new(MathF.Round(p.X * 1e6f), MathF.Round(p.Y * 1e6f), MathF.Round(p.Z * 1e6f));
    }

    [Theory]
    [InlineData("DIN912-M3x10")]
    [InlineData("DIN933-M8x60")]
    [InlineData("DIN934-M3")]
    [InlineData("DIN125-M8")]
    [InlineData("608-2Z")]
    [InlineData("S-05-03-N")]
    public void Commercial_meshes_are_closed_with_outward_normals(string id)
    {
        var mesh = CommercialMesh.Build(Commercials(), id);
        AssertClosed(mesh);
        Assert.True(VolumeMm3(mesh) > 0);
    }

    /// <summary>Volumen de la malla frente al de la pieza (36 tramos: el polígono inscrito pierde 0,5 % del círculo).</summary>
    [Fact]
    public void Commercial_mesh_volumes_match_the_table()
    {
        var c = Commercials();
        double polygon = 36 / (2 * Math.PI) * Math.Sin(2 * Math.PI / 36);
        static double Disc(double d, double h) => Math.PI / 4 * d * d * h;
        Near((Disc(22, 7) - Disc(8, 7)) * polygon, VolumeMm3(CommercialMesh.Build(c, "608-2Z")));
        Near(Disc(5, 3) * polygon, VolumeMm3(CommercialMesh.Build(c, "S-05-03-N")));
        // M8 × 60 hexagonal: cabeza de entrecaras 13 (área 2·√3·(s/2)²) y k 5,3, más caña de Ø 8 × 60.
        Near(2 * Math.Sqrt(3) * 6.5 * 6.5 * 5.3 + Disc(8, 60) * polygon, VolumeMm3(CommercialMesh.Build(c, "DIN933-M8x60")));
        // Tuerca M3: hexágono de 5,5 × 2,4 menos el agujero de Ø 3.
        Near(2 * Math.Sqrt(3) * 2.75 * 2.75 * 2.4 - Disc(3, 2.4) * polygon, VolumeMm3(CommercialMesh.Build(c, "DIN934-M3")));
        var pvc = CommercialMesh.Build(c, "tubo-pvc-1/2-rde13.5", 400);
        AssertClosed(pvc);
        Near((Disc(21.34, 400) - Disc(21.34 - 2 * 1.58, 400)) * polygon, VolumeMm3(pvc));
        Assert.Equal(0.4f, pvc.Max.Y, 4);
        Assert.Equal(0.011f, CommercialMesh.Build(c, "608-2Z").Max.X, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => CommercialMesh.Build(c, "varilla-3"));
    }

    private static void Near(double expected, double actual) => Assert.True(Math.Abs(actual - expected) <= 1e-4 * expected, $"{actual} frente a {expected}");

    [Theory]
    [InlineData("DIN912-M3x7")]
    [InlineData("DIN912-M3")]
    [InlineData("DIN912-M10x20")]
    [InlineData("6000-2Z")]
    public void Unknown_or_non_stock_commercials_are_rejected(string id)
    {
        var ex = Record.Exception(() => CommercialMesh.Build(Commercials(), id));
        Assert.True(ex is ArgumentException or KeyNotFoundException, ex?.GetType().Name);
    }
}
