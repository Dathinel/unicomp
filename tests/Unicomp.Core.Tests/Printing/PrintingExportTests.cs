// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.IO.Compression;
using System.Numerics;
using System.Xml.Linq;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Printing;
using GVec = Unicomp.Core.Geometry.Vector3;

namespace Unicomp.Core.Tests.Printing;

/// <summary>Ronda C7: 3MF con materiales y ajustes por objeto, piezas modeladas en la lista y en las tandas, y el mapa de voladizos.</summary>
public class PrintingExportTests
{
    private static PartMesh Cube(float s = 10)
    {
        float[] v = [0, 0, 0, s, 0, 0, s, s, 0, 0, s, 0, 0, 0, s, s, 0, s, s, s, s, 0, s, s];
        uint[] t = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7];
        return new PartMesh(v, t);
    }

    [Fact]
    public void A_3mf_carries_material_colours_and_per_object_slicer_settings_and_reads_back()
    {
        var print = new PrintSettings(new GVec(0, 0, 1), 35, 5, 0.16) { Brim = 4 };
        using var ms = new MemoryStream();
        ThreeMf.Write(ms, [
            new ThreeMfObject("Soporte", Cube(), Matrix4x4.Identity, "PLA") { Color = MechanicsMesh.HexOf("pla-fdm"), Print = print },
            new ThreeMfObject("Tapa", Cube(5), Matrix4x4.CreateTranslation(20, 0, 0), "PETG") { Color = MechanicsMesh.HexOf("petg-fdm"), Print = PrintSettings.Default },
        ]);
        ms.Position = 0;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: true))
        {
            XNamespace ns = ThreeMf.CoreNamespace;
            var model = XDocument.Load(zip.GetEntry("3D/3dmodel.model")!.Open());
            var bases = model.Descendants(ns + "base").ToList();
            Assert.Equal(["PLA", "PETG"], bases.Select(b => (string)b.Attribute("name")!));
            Assert.Equal(MechanicsMesh.HexOf("petg-fdm"), (string)bases[1].Attribute("displaycolor")!);
            Assert.Equal("1", (string)model.Descendants(ns + "object").Last().Attribute("pindex")!);

            var prusa = XDocument.Load(zip.GetEntry("Metadata/Slic3r_PE_model.config")!.Open());
            string Get(XDocument d, string obj, string key) => (string)d.Descendants("object").Single(o => (string)o.Attribute("id")! == obj)
                .Elements("metadata").Single(m => (string)m.Attribute("key")! == key).Attribute("value")!;
            Assert.Equal("0.16", Get(prusa, "2", "layer_height"));
            Assert.Equal("5", Get(prusa, "2", "perimeters"));
            Assert.Equal("35%", Get(prusa, "2", "fill_density"));
            Assert.Equal("4", Get(prusa, "2", "brim_width"));
            Assert.Equal("11", (string)prusa.Descendants("volume").First().Attribute("lastid")!);
            var orca = XDocument.Load(zip.GetEntry("Metadata/model_settings.config")!.Open());
            Assert.Equal("5", Get(orca, "2", "wall_loops"));
            Assert.Equal("20%", Get(orca, "3", "sparse_infill_density"));
        }

        ms.Position = 0;
        var back = ThreeMf.Read(ms);
        Assert.Equal(2, back.Count);
        Assert.Equal(1000, back[0].Mesh.Volume, 1);
    }

    [Fact]
    public void Modeled_printed_parts_enter_the_bill_the_batches_and_their_mass_with_their_tessellation()
    {
        var model = new MechanicsModel();
        CalibrationCoupon.AddTo(model);
        var inst = model.Parts.Single();
        Assert.Empty(PrintBatches.Build(model));
        model.ModeledMeshes[inst.Id] = Cube(20);
        var batches = PrintBatches.Build(model);
        Assert.Single(batches);
        Assert.Equal(inst.Id, batches[0].Items.Single().PartId);
        var line = MechanicsBom.Build(model, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Single(l => l.Name == CalibrationCoupon.Name);
        Assert.True(line.MassGrams > 0);
    }

    [Fact]
    public void Printer_calibration_round_trips_and_an_older_file_takes_the_defaults()
    {
        var a = new Unicomp.Core.Serialization.Assembly();
        a.Mechanics.Printer = CalibrationCoupon.Apply(a.Mechanics.Printer, 55, 20, 0.15, 0.1, 0.3, 0.4, "2026-11-16");
        string json = Unicomp.Core.Serialization.AssemblyJson.Write(a);
        var back = Unicomp.Core.Serialization.AssemblyJson.Read(json).Mechanics.Printer;
        Assert.Equal(a.Mechanics.Printer, back);
        // Un montaje de antes de C7 no trae la calibración: toma los valores de partida, no ceros.
        string old = System.Text.RegularExpressions.Regex.Replace(json, ",\\s*\"(nozzle|overhangAngle|maxBridge|shortOverhang|slidingFit|pressFit|threadClearance|calibrated)\": [^,\\r\\n}]+", "");
        Assert.DoesNotContain("overhangAngle", old, StringComparison.Ordinal);
        var before = Unicomp.Core.Serialization.AssemblyJson.Read(old).Mechanics.Printer;
        Assert.Equal((0.4, 45.0, 10.0, 0.2, null as string), (before.Nozzle, before.OverhangAngle, before.MaxBridge, before.SlidingFit, before.Calibrated));
    }

    [Fact]
    public void The_overhang_map_paints_each_triangle_by_its_facet()
    {
        var cube = Cube();
        var a = BuildAnalysis.Run(cube, -Vector3.UnitZ, new PrinterSettings(), cell: 0.25);
        var map = OverhangMap.Build(cube, a, Vector4.One);
        Assert.Equal(36, map.Positions.Count);
        // Boca abajo: la cara de z = 10 apoya en la cama (verde) y nada pide soporte.
        Assert.Equal(6, map.Colors.Count(c => c == OverhangMap.Bed));
        Assert.DoesNotContain(OverhangMap.Overhang, map.Colors);
        Assert.Equal(0.01f, map.Positions.Max(p => p.X), 5);
    }
}
