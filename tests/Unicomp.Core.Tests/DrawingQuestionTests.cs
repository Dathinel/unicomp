// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Drawings;
using Unicomp.Core.Geometry;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

public partial class DrawingTests
{
    // ---------------- M3.7: antes de exportar ----------------

    [Fact]
    public void Exporting_without_material_asks_for_it_and_with_everything_filled_it_asks_nothing()
    {
        var part = Plate(100, (20, 25)) with { MaterialId = null, Finish = "" };
        var (m, ctx) = PlateModel(part);
        var lib = MechanicsLibraryTests.Materials();
        m.Sheets.Add(new DrawingSheet("H1", "P1"));
        var q = DrawingQuestions.Missing(m, m.Sheets[0], lib, MechanicsLibraryTests.Commercials());
        Assert.Equal([DrawingQuestions.Material, DrawingQuestions.Thickness, DrawingQuestions.Finish, DrawingQuestions.Quantity, DrawingQuestions.Kerf, DrawingQuestions.Tolerance, DrawingQuestions.Title, DrawingQuestions.Number, DrawingQuestions.Author], q.Select(x => x.Field));
        Assert.Equal("3", q.Single(x => x.Field == DrawingQuestions.Thickness).Proposed);
        Assert.Equal("0,15", q.Single(x => x.Field == DrawingQuestions.Kerf).Proposed);
        Assert.Equal("ISO 2768-m", q.Single(x => x.Field == DrawingQuestions.Tolerance).Proposed);
        // El alias no se propone desde el perfil del equipo.
        Assert.Equal("", q.Single(x => x.Field == DrawingQuestions.Author).Proposed);
        Assert.NotEmpty(DrawingQuestions.Blockers(m, m.Sheets[0], lib, MechanicsLibraryTests.Commercials(), null));

        var errors = DrawingQuestions.Apply(m, "H1", new Dictionary<string, string>
        {
            [DrawingQuestions.Material] = "mdf", [DrawingQuestions.Thickness] = "3,05", [DrawingQuestions.Finish] = "Lijado", [DrawingQuestions.Quantity] = "2",
            [DrawingQuestions.Kerf] = "0,2", [DrawingQuestions.Tolerance] = "ISO 2768-m", [DrawingQuestions.Title] = "Placa", [DrawingQuestions.Number] = "UC-P1", [DrawingQuestions.Author] = "dlz",
        }, lib);
        Assert.Empty(errors);
        Assert.Empty(DrawingQuestions.Missing(m, m.Sheets[0], lib, MechanicsLibraryTests.Commercials()));
        var page = DrawingBuilder.Build(ctx, m.Sheets[0]);
        Assert.Empty(DrawingQuestions.Blockers(m, m.Sheets[0], lib, MechanicsLibraryTests.Commercials(), page));
        // Las respuestas van a la pieza y al montaje (una sola verdad, D-001 y D-018): el plano solo guarda que se confirmaron.
        Assert.Equal("mdf", m.Parts[0].MaterialId);
        Assert.Equal(3.05, StrengthChecks.RealThickness(m, m.Parts[0]), 9);
        Assert.Equal(2, m.Parts[0].Quantity);
        Assert.Equal(0.2, m.Kerf, 9);
        Assert.Contains(DrawingQuestions.Thickness, m.Sheets[0].Confirmed);
        // Y el cajetín, la cota del espesor y la masa dicen lo mismo.
        Assert.Equal("3,05 mm (nom. 3)", page.Title.Thickness);
        Assert.Equal("2", page.Title.Quantity);
        Assert.Equal(3.05, page.Dimensions.Single(d => d.AutoKey == "top:T").Value, 2);
        Assert.Equal(MechanicsBom.NetArea(m, m.Parts[0]) * 3.05 * lib.Find("mdf")!.Density * 1e-6, DrawingBuilder.Mass(ctx, m.Parts[0])!.Value, 6);

        // Confirmar el espesor que ya da la pieza no pisa su expresión.
        m.Parts[0] = m.Parts[0] with { Thickness = "T+0.05" };
        Assert.Empty(DrawingQuestions.Apply(m, "H1", new Dictionary<string, string> { [DrawingQuestions.Thickness] = "3,05" }, lib));
        Assert.Equal("T+0.05", m.Parts[0].Thickness);

        Assert.Single(DrawingQuestions.Apply(m, "H1", new Dictionary<string, string> { [DrawingQuestions.Quantity] = "dos" }, lib));
        Assert.Single(DrawingQuestions.Apply(m, "H1", new Dictionary<string, string> { [DrawingQuestions.Material] = "unobtanio" }, lib));
        Assert.Single(DrawingQuestions.Apply(m, "H1", new Dictionary<string, string> { [DrawingQuestions.Kerf] = "-1" }, lib));
    }

    [Fact]
    public void A_printed_part_asks_for_infill_perimeters_and_orientation_and_writes_them_to_the_part()
    {
        var part = Plate(100, (20, 25)) with { Process = Process.Fdm, MaterialId = "pla-fdm" };
        var (m, _) = PlateModel(part);
        var lib = MechanicsLibraryTests.Materials();
        m.Sheets.Add(new DrawingSheet("H1", "P1") { GeneralTolerance = "ISO 2768-m", Fields = new TitleBlockFields { Title = "Placa", Number = "UC-P1", Author = "dlz" } });
        var q = DrawingQuestions.Missing(m, m.Sheets[0], lib, MechanicsLibraryTests.Commercials());
        Assert.DoesNotContain(q, x => x.Field == DrawingQuestions.Kerf);
        Assert.Equal("20", q.Single(x => x.Field == DrawingQuestions.Infill).Proposed);
        Assert.Equal("4", q.Single(x => x.Field == DrawingQuestions.Perimeters).Proposed);
        Assert.Equal("+z", q.Single(x => x.Field == DrawingQuestions.Orientation).Proposed);

        var errors = DrawingQuestions.Apply(m, "H1", new Dictionary<string, string>
        {
            [DrawingQuestions.Thickness] = "3", [DrawingQuestions.Quantity] = "1", [DrawingQuestions.Infill] = "40", [DrawingQuestions.Perimeters] = "3", [DrawingQuestions.Orientation] = "-x",
        }, lib);
        Assert.Empty(errors);
        Assert.Empty(DrawingQuestions.Missing(m, m.Sheets[0], lib, MechanicsLibraryTests.Commercials()));
        var print = m.Parts[0].Print!;
        Assert.Equal(40, print.Infill);
        Assert.Equal(3, print.Perimeters);
        Assert.Equal(new Vector3(-1, 0, 0), print.BuildDirection);
        Assert.Single(DrawingQuestions.Apply(m, "H1", new Dictionary<string, string> { [DrawingQuestions.Infill] = "140" }, lib));
    }

    private static DrawingSheet ReadySheet(string partId) => new(partId == "P1" ? "H1" : "H2", partId)
    {
        Fields = new TitleBlockFields { Title = "Placa", Number = "UC-P1", Author = "dlz" }, GeneralTolerance = "ISO 2768-m",
        Confirmed = [DrawingQuestions.Thickness, DrawingQuestions.Quantity, DrawingQuestions.Kerf],
    };

    [Fact]
    public void An_orphan_dimension_blocks_the_export_with_its_reason()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25), (80, 25)));
        var sheet = AutoDimensions.Add(ReadySheet("P1"), "front", DimensionKind.Diameter, ViewFeatures.CircleAnchor(80, 25, 3));
        m.Sheets.Add(sheet);
        var lib = MechanicsLibraryTests.Materials();
        Assert.Empty(DrawingQuestions.Blockers(m, sheet, lib, MechanicsLibraryTests.Commercials(), DrawingBuilder.Build(ctx, sheet)));
        m.Parts[0] = Plate(100, (20, 25));
        var blockers = DrawingQuestions.Blockers(m, sheet, lib, MechanicsLibraryTests.Commercials(), DrawingBuilder.Build(ctx, sheet));
        // El motivo dice la cota como se ve en el plano, no su clave interna.
        Assert.Equal("La cota Ø6 de la vista «Alzado» medía algo que ya no está en la pieza: bórrela o vuelva a acotar.", Assert.Single(blockers));
    }

    [Fact]
    public void A_tolerance_that_no_longer_fits_its_dimension_blocks_the_export()
    {
        var (m, ctx) = PlateModel(Plate(100, (20, 25)));
        var lib = MechanicsLibraryTests.Materials();
        var sheet = ReadySheet("P1");
        var w = DrawingBuilder.Build(ctx, sheet).Dimensions.Single(d => d.AutoKey == "front:W");
        sheet = AutoDimensions.SetTolerance(sheet, w, "H7");
        m.Sheets.Add(sheet);
        Assert.Empty(DrawingQuestions.Blockers(m, sheet, lib, MechanicsLibraryTests.Commercials(), DrawingBuilder.Build(ctx, sheet)));
        // La placa pasa de 500 mm: ISO 286 ya no da H7, y el plano no sale con «(?)».
        m.Parts[0] = Plate(600, (20, 25));
        var blockers = DrawingQuestions.Blockers(m, sheet, lib, MechanicsLibraryTests.Commercials(), DrawingBuilder.Build(ctx, sheet));
        Assert.Contains(blockers, b => b.StartsWith("La tolerancia «H7»", StringComparison.Ordinal));
        // Y un texto raro que llegó en montaje.json, igual.
        sheet = sheet with { Dimensions = [sheet.Dimensions[0] with { Tolerance = "más o menos" }] };
        m.Parts[0] = Plate(100, (20, 25));
        Assert.Contains(DrawingQuestions.Blockers(m, sheet, lib, MechanicsLibraryTests.Commercials(), DrawingBuilder.Build(ctx, sheet)), b => b.StartsWith("La tolerancia «más o menos»", StringComparison.Ordinal));
    }
}
