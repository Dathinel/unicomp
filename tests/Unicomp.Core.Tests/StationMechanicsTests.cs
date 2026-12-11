// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

/// <summary>
/// La mecánica de la estación (ronda M1.9) contra mecanica.py: las mismas piezas con las mismas medidas, las mismas hojas, las salidas
/// SVG, DXF y PDF a 1:1, el cambio en cadena MDF ↔ cartón y el bloqueo de la exportación. La referencia (Datos\estacion\mecanica\
/// estacion-referencia.json) la sacó mecanica.py con sus funciones carton(), mdf(), hojas_carton() y empacar().
/// </summary>
public class StationMechanicsTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "Datos", "estacion", "mecanica");

    private static JsonElement Reference() => JsonDocument.Parse(File.ReadAllText(Path.Combine(Data, "estacion-referencia.json"))).RootElement;

    // Write exige las interferencias de este montaje (D-015): las que lo escriben las calculan (en el cartón, sus pestañas planas van en ámbar).
    private static FabricationExport Export(Assembly a, bool write = false) =>
        new(a.Mechanics, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials())
        {
            Title = "Estación meteorológica",
            Interference = write ? Interference.Check(a.Mechanics, MechanicsLibraryTests.Commercials()) : null,
        };

    /// <summary>Área del contorno mayor y de los demás contornos de corte cerrados de una pieza (mm²).</summary>
    private static (double Outer, double Holes, double W, double H) Measure(Drawing2D d)
    {
        var areas = d.Polylines.Where(p => p.Layer == Layer.Cut && p.Closed).Select(p => Math.Abs(Geometry2D.Area(p.Vertices)))
            .Concat(d.Circles.Where(c => c.Layer == Layer.Cut).Select(c => Math.PI * c.R * c.R)).OrderDescending().ToList();
        var (min, max) = d.Bounds();
        return (areas[0], areas.Skip(1).Sum(), max.X - min.X, max.Y - min.Y);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_piece_of_mecanica_py_is_in_the_assembly_with_its_measures(bool cardboard)
    {
        var a = cardboard ? StationMechanics.Cardboard() : StationMechanics.Mdf();
        var refs = Reference().GetProperty(cardboard ? "carton" : "mdf").EnumerateArray()
            .GroupBy(r => r.GetProperty("name").GetString()!).ToList();
        // El MDF lleva además el faldón de cartulina (no va en MDF): se compara con mdf() solo lo del láser.
        var sheets = a.Mechanics.Parts.Where(p => p.Kind == PartKind.Sheet && p.Process == (cardboard ? Mechanics.Process.HandCut : Mechanics.Process.Laser)).ToList();
        foreach (var g in refs)
        {
            var part = sheets.SingleOrDefault(p => p.Name == g.Key);
            Assert.True(part is not null, $"falta «{g.Key}»");
            var r = g.First();
            int qty = g.Sum(x => x.GetProperty("qty").GetInt32());
            int mine = part.Quantity;
            Assert.True(qty == mine, $"{g.Key}: {mine} en vez de {qty}");
            var m = Measure(part.Profile!.Evaluate(StrengthChecks.Variables(a.Mechanics, part)));
            Assert.True(Math.Abs(m.W - r.GetProperty("w").GetDouble()) < 0.2 && Math.Abs(m.H - r.GetProperty("h").GetDouble()) < 0.2,
                $"{g.Key}: {m.W:0.##} × {m.H:0.##} en vez de {r.GetProperty("w").GetDouble()} × {r.GetProperty("h").GetDouble()}");
            double outer = r.GetProperty("outer").GetDouble(), holes = r.GetProperty("holes").GetDouble();
            // mecanica.py dibuja los círculos como polígonos de lados de 1,2 mm: el área exacta difiere hasta un 0,6 % del contorno.
            Assert.True(Math.Abs(m.Outer - m.Holes - (outer - holes)) <= 0.01 * outer + 0.5, $"{g.Key}: área neta {m.Outer - m.Holes:0.#} mm² en vez de {outer - holes:0.#}");
        }

        Assert.Equal(refs.Count, sheets.Count);
    }

    [Fact]
    public void Laser_sheets_are_the_two_of_mecanica_py_with_the_same_pieces()
    {
        var batches = Export(StationMechanics.Mdf()).LaserBatches();
        var batch = Assert.Single(batches);
        Assert.Equal(("mdf", 3.0), (batch.MaterialId, batch.Thickness));
        var expected = Reference().GetProperty("mdf_sheets").EnumerateArray().Select(s => s.EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal).ToList()).ToList();
        Assert.Equal(expected.Count, batch.Sheets.Count);
        for (int i = 0; i < expected.Count; i++)
            Assert.Equal(expected[i], batch.Sheets[i].Select(p => p.Item.Name).Order(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public void Cardboard_templates_take_the_eight_a4_pages_of_plantillas_pdf()
    {
        var items = Export(StationMechanics.Cardboard()).TemplateItems();
        var (w, h) = TemplatePdf.Usable;
        var pages = Nesting.Pack([.. items.Select(p => p with { MinWidth = 1.25 * p.Label.Length })], w, h, 6, 5);
        var expected = Reference().GetProperty("carton_sheets").EnumerateArray().Select(s => s.EnumerateArray().Select(x => x.GetString()!).Order(StringComparer.Ordinal).ToList()).ToList();
        Assert.Equal(expected, pages.Select(p => p.Select(x => x.Item.Name).Order(StringComparer.Ordinal).ToList()).ToList());
    }

    /// <summary>Piezas de una hoja de láser como (ancho, alto, área neta) ordenadas, para comparar dos SVG.</summary>
    /// <summary>
    /// Sin el disco de Ø21,3 que cae del hueco Ø100 de la plantilla de platos: Unicomp lo ve como pieza (crece k/2) y mecanica.py como
    /// agujero (encoge k/2), así que difieren en 0,15 mm; es retal.
    /// </summary>
    private static List<ImportedSheetPiece> WithoutIsland(List<ImportedSheetPiece> pieces)
    {
        var islands = pieces.Where(p => Math.Abs(p.Width - 21.15) < 0.3 && p.Holes == 0).ToList();
        Assert.True(islands.Count <= 1);
        return [.. pieces.Except(islands)];
    }

    private static List<(double W, double H, double A)> Signature(IEnumerable<ImportedSheetPiece> pieces) =>
        [.. WithoutIsland([.. pieces]).Select(p => (Math.Round(p.Width, 1), Math.Round(p.Height, 1), p.Area)).OrderBy(x => x.Item1).ThenBy(x => x.Item2).ThenBy(x => x.Area)];

    [Fact]
    public void Exported_svg_matches_the_laser_sheets_of_the_project_within_tolerance()
    {
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-mec-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = Export(StationMechanics.Mdf(), write: true).Write(dir);
            var svgs = files.Where(f => f.Path.EndsWith(".svg", StringComparison.Ordinal)).Select(f => f.Path).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(2, svgs.Count);
            for (int i = 0; i < 2; i++)
            {
                var mine = Signature(SheetImport.FromSvg(File.ReadAllText(svgs[i]), StationMechanics.Kerf));
                var theirs = Signature(SheetImport.FromSvg(File.ReadAllText(Path.Combine(Data, $"hoja_{i + 1}.svg")), StationMechanics.Kerf));
                Assert.Equal(theirs.Count, mine.Count);
                for (int k = 0; k < mine.Count; k++)
                {
                    Assert.True(Math.Abs(mine[k].W - theirs[k].W) <= 0.2 && Math.Abs(mine[k].H - theirs[k].H) <= 0.2, $"hoja {i + 1}, pieza {k}: {mine[k]} contra {theirs[k]}");
                    Assert.True(Math.Abs(mine[k].A - theirs[k].A) <= 0.01 * theirs[k].A + 1, $"hoja {i + 1}, pieza {k}: área {mine[k].A:0.#} contra {theirs[k].A:0.#}");
                }
            }

            // El SVG es 1:1 en mm: 600 × 400 con viewBox en mm, y el corte en rojo de 0,1 mm.
            string svg = File.ReadAllText(svgs[0]);
            Assert.Contains("width=\"600mm\" height=\"400mm\" viewBox=\"0 0 600 400\"", svg, StringComparison.Ordinal);
            Assert.Contains("stroke=\"#FF0000\" stroke-width=\"0.1\"", svg, StringComparison.Ordinal);
            Assert.Contains("inkscape:groupmode=\"layer\"", svg, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Importing_the_project_laser_svgs_gives_its_pieces_within_half_a_percent()
    {
        var reference = Reference().GetProperty("mdf").EnumerateArray()
            .Select(r => r.GetProperty("outer").GetDouble() - r.GetProperty("holes").GetDouble()
                // mecanica.py resta el disco de Ø21,3 de la plantilla de platos aunque cae dentro del hueco Ø100 (ya restado).
                + (r.GetProperty("name").GetString() == "Plantilla de platos" ? Math.PI * 10.65 * 10.65 : 0)).Order().ToList();
        var imported = new[] { "hoja_1.svg", "hoja_2.svg" }.SelectMany(f => WithoutIsland(SheetImport.FromSvg(File.ReadAllText(Path.Combine(Data, f)), StationMechanics.Kerf)))
            .Select(p => p.Area).Order().ToList();
        Assert.Equal(reference.Count, imported.Count);
        for (int i = 0; i < reference.Count; i++) Assert.True(Math.Abs(imported[i] - reference[i]) <= 0.005 * reference[i], $"pieza {i}: {imported[i]:0.##} contra {reference[i]:0.##}");
    }

    [Fact]
    public void Exported_dxf_is_r12_and_reads_back_at_one_to_one()
    {
        var e = Export(StationMechanics.Mdf());
        var sheet = e.LaserSheet(e.LaserBatches()[0].Sheets[1]);
        string dxf = DxfWriter.Write(sheet, "mm");
        Assert.Contains("$ACADVER\r\n  1\r\nAC1009", dxf, StringComparison.Ordinal);
        Assert.Contains("CORTE\r\n 70\r\n0\r\n 62\r\n1", dxf, StringComparison.Ordinal);
        var back = SheetImport.FromDxf(dxf, StationMechanics.Kerf);
        var direct = SheetImport.Group(sheet, StationMechanics.Kerf);
        Assert.Equal(Signature(direct).Select(x => (x.W, x.H, Math.Round(x.A, 2))), Signature(back).Select(x => (x.W, x.H, Math.Round(x.A, 2))));
        // Un aro separador (Ø14 con agujero de Ø3,3) mide lo mismo que en el modelo: 1:1 exacto.
        var ring = back.First(p => Math.Abs(p.Width - 14) < 1e-6);
        Assert.Equal(Math.PI * (49 - 1.65 * 1.65), ring.Area, 6);
    }

    [Fact]
    public void Template_pdf_is_one_to_one_with_its_100_mm_ruler_and_exact_xref()
    {
        byte[] pdf = TemplatePdf.Write("Estación", Export(StationMechanics.Cardboard()).TemplateItems());
        string text = Encoding.Latin1.GetString(pdf);
        Assert.StartsWith("%PDF-1.4", text, StringComparison.Ordinal);
        // A4 apaisado exacto y una regla por hoja de 100 mm = 283,4646 pt.
        Assert.Equal(8, Regex.Count(text, @"/MediaBox \[0 0 841\.8898 595\.2756\]"));
        var rulers = Regex.Matches(text, @"([\d.]+) ([\d.]+) m ([\d.]+) \2 l S");
        Assert.Equal(8, rulers.Count(r => Math.Abs(double.Parse(r.Groups[3].Value, CultureInfo.InvariantCulture) - double.Parse(r.Groups[1].Value, CultureInfo.InvariantCulture) - 283.4646) < 1e-3));
        // Cada entrada de la xref apunta a su «n 0 obj».
        int xref = int.Parse(Regex.Match(text, @"startxref\n(\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
        var entries = Regex.Matches(text[xref..], @"(\d{10}) 00000 n ");
        Assert.True(entries.Count > 10);
        for (int i = 0; i < entries.Count; i++)
        {
            int at = int.Parse(entries[i].Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.StartsWith($"{i + 1} 0 obj", text[at..], StringComparison.Ordinal);
        }

        // La ñ y las tildes van en WinAnsi (un byte cada una).
        Assert.Contains("(Frontón A ×1  lado del mástil)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Station_checks_pass_and_say_their_numbers()
    {
        foreach (var a in new[] { StationMechanics.Mdf(), StationMechanics.Cardboard() })
        {
            var results = Export(a).Checks();
            Assert.DoesNotContain(results, r => r.Blocks);
            Assert.Contains(results, r => r.Id == "C6" && r.Stress > 2200 && r.Stress < 2300);
        }
    }

    [Fact]
    public void Mdf_to_cardboard_changes_in_chain_slots_bill_and_checks()
    {
        var a = StationMechanics.Mdf();
        var m = a.Mechanics;
        var before = Export(a);
        var bomBefore = MechanicsBom.Build(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        var c5Before = before.Checks().Single(c => c.Id == "C5");
        Assert.Equal("MPa", c5Before.Unit);

        int changed = MechanicsEdits.ReplaceSheetMaterial(m, "mdf", 3, "carton-corrugado-c", 3.3);
        Assert.Equal(m.Parts.Count(p => p.MaterialId == "carton-corrugado-c"), changed);
        var after = Export(a);
        // Las ranuras de la base siguen a T: 3,3 mm.
        var baseDrawing = m.Parts.Single(p => p.Name == "Base").Profile!.Evaluate(StrengthChecks.Variables(m, m.Parts.Single(p => p.Name == "Base")));
        Assert.Contains(baseDrawing.Polylines, p => p.Layer == Layer.Cut && Math.Abs(Width(p) - 3.3) < 1e-9);
        var results = after.Checks();
        // Los encajes siguen bien (todo pasó a 3,3), pero la base de una sola capa de cartón se aplasta con el mástil: ahora manda el ECT.
        Assert.DoesNotContain(results, r => r.Id.StartsWith("encaje:", StringComparison.Ordinal) && r.Blocks);
        var c5 = results.Single(c => c.Id == "C5");
        Assert.Equal("N/mm", c5.Unit);
        Assert.True(c5.Blocks);
        Assert.Contains("ECT", c5.Why, StringComparison.Ordinal);
        var bom = MechanicsBom.Build(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        Assert.Contains(bom, l => l.Name.StartsWith("Cartón corrugado", StringComparison.Ordinal) && l.Name.EndsWith("3,3 mm", StringComparison.Ordinal));
        Assert.DoesNotContain(bom, l => l.Name.StartsWith("MDF", StringComparison.Ordinal));
        Assert.True(MechanicsBom.TotalMass(bom) < MechanicsBom.TotalMass(bomBefore));
    }

    private static double Width(Polyline p)
    {
        var xs = p.Vertices.Select(v => v.X).ToList();
        var ys = p.Vertices.Select(v => v.Y).ToList();
        return Math.Min(xs.Max() - xs.Min(), ys.Max() - ys.Min());
    }

    [Fact]
    public void A_wall_of_another_thickness_blocks_the_export_and_says_where()
    {
        var a = StationMechanics.Mdf();
        Assert.True(MechanicsEdits.ReplacePartMaterial(a.Mechanics, a.Mechanics.Parts.Single(p => p.Name == "Base").Id, "carton-corrugado-c", 3.3));
        var e = Export(a);
        var reasons = e.Blockers();
        Assert.Contains(reasons, r => r.Contains("Muro largo 1", StringComparison.Ordinal) && r.Contains("floja", StringComparison.Ordinal));
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-mec-" + Guid.NewGuid().ToString("N"));
        var ex = Assert.Throws<FabricationBlockedException>(() => e.Write(dir));
        Assert.NotEmpty(ex.Reasons);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Folded_cardboard_pieces_cannot_go_to_mdf()
    {
        var a = StationMechanics.Cardboard();
        MechanicsEdits.ReplaceSheetMaterial(a.Mechanics, "carton-corrugado-c", null, "mdf", 3);
        var reasons = Export(a).Blockers();
        Assert.Contains(reasons, r => r.Contains("Muro largo", StringComparison.Ordinal) && r.Contains("no se dobla", StringComparison.Ordinal));
    }

    [Fact]
    public void The_magnet_gap_is_the_3_6_mm_of_mecanica_md()
    {
        Assert.Equal(3.6, StationMechanics.Heights(6, 6)["gap"], 9);
        Assert.Equal(3.6, StationMechanics.Heights(3, 3)["gap"], 9);
        Assert.True(StationMechanics.Heights(6, 6)["tornillo"] <= 60);
        // CALCULOS.md §6.6: N50 con Br 1,42 T y el elemento 0,8 mm bajo la cara marcada: 732,4 G a 3,8 mm y 464,1 G a 4,8 mm.
        Assert.Equal(732.4, Formulas.DiscMagnetField(1.42, 2.5, 3, 3.8) * 1e4, 1);
        Assert.Equal(464.1, Formulas.DiscMagnetField(1.42, 2.5, 3, 4.8) * 1e4, 1);
        // Con la luz de 3,6 mm, la caída en AO con la sensibilidad mínima (0,66 mV/G × 0,8696) queda justo en el umbral de 0,3 V (MECANICA.md).
        double gauss = Formulas.DiscMagnetField(1.42, 2.5, 3, StationMechanics.Heights(6, 6)["gap"] + 0.8) * 1e4;
        Assert.InRange(0.8696 * 0.66e-3 * gauss, 0.30, 0.33);
    }

    /// <summary>
    /// El 49E del KY-024 tiene la malla del SS49E de la biblioteca (TO-92S de 4 × 3 × 1,52 mm con patas de 14,5): importada del GLB con
    /// <see cref="MechanicsImport.Read"/>, en mm, y en la pieza con el centro del cuerpo en el punto del sensor.
    /// </summary>
    [Fact]
    public void The_49E_has_the_SS49E_mesh_from_the_library()
    {
        var read = Assert.Single(MechanicsImport.Read(Path.Combine(AppContext.BaseDirectory, "Datos", "SS49E.glb")));
        Assert.Equal("SS49E", read.Name);
        Assert.Equal(4.0, read.Mesh.Size.X, 0.05);
        Assert.Equal(17.5, read.Mesh.Size.Y, 0.05);
        Assert.Equal(1.6, read.Mesh.Size.Z, 0.1);
        var m = StationMechanics.Mdf().Mechanics;
        var hall = Assert.Single(m.Parts, p => p.Device == "KY1");
        var mesh = m.MeshOf(hall)!;
        // Cara marcada hacia −Y de la pieza y patas a lo largo de −Z; el cuerpo, centrado en el origen.
        Assert.Equal(1.6, mesh.Size.Y, 0.1);
        Assert.InRange(mesh.Min.Y, -0.9, -0.7);
        Assert.InRange(mesh.Min.Z, -16.1, -15.9);
    }

    /// <summary>guias\estacion-mecanica*.unicomp son lo que da este constructor; con UNICOMP_REGENERAR=1 se reescriben.</summary>
    [Theory]
    [InlineData("estacion-mecanica.unicomp", false)]
    [InlineData("estacion-mecanica-carton.unicomp", true)]
    public void The_shipped_station_assemblies_are_the_built_ones(string file, bool cardboard)
    {
        string path = Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "guias", file);
        var built = cardboard ? StationMechanics.Cardboard() : StationMechanics.Mdf();
        string json = AssemblyJson.Write(built);
        if (Environment.GetEnvironmentVariable("UNICOMP_REGENERAR") == "1")
        {
            using var fs = File.Create(path);
            UnicompFile.Save(fs, built, null);
        }

        using var read = File.OpenRead(path);
        Assert.Equal(json, AssemblyJson.Write(UnicompFile.Load(read)));
    }

    /// <summary>Con UNICOMP_MECANICA_SALIDA, deja las salidas de las dos casetas en esa carpeta para mirarlas (prueba de desarrollo).</summary>
    [Fact]
    public void Writes_the_station_outputs_when_asked()
    {
        if (Environment.GetEnvironmentVariable("UNICOMP_MECANICA_SALIDA") is not { Length: > 0 } dir) return;
        Export(StationMechanics.Mdf(), write: true).Write(Path.Combine(dir, "mdf"));
        Export(StationMechanics.Cardboard(), write: true).Write(Path.Combine(dir, "carton"));
        Assert.True(File.Exists(Path.Combine(dir, "carton", "plantillas.pdf")));
    }

    [Fact]
    public void A_chain_change_is_one_undo_step()
    {
        var views = new Sync.CircuitViews(TestCatalog.Create(), StationMechanics.Mdf());
        views.EditMechanics("cambiar mdf por cartón", m => MechanicsEdits.ReplaceSheetMaterial(m, "mdf", 3, "carton-corrugado-c", 3.3));
        Assert.DoesNotContain(views.Assembly.Mechanics.Parts, p => p.MaterialId == "mdf");
        views.Undo();
        Assert.Equal(StationMechanics.Mdf().Mechanics.Parts.Count(p => p.MaterialId == "mdf"), views.Assembly.Mechanics.Parts.Count(p => p.MaterialId == "mdf"));
        Assert.Equal("cambiar mdf por cartón", views.History.RedoLabel);
    }
}
