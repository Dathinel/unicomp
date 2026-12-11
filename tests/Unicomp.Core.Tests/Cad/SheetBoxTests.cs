// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.Json;
using Unicomp.Core.Cad;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests.Cad;

/// <summary>
/// Ronda C5 (diseno-cad.md §5.1): la caja de láminas. La caseta de la estación sale del generador con las mismas láminas que
/// mecanica.py (Datos\estacion\mecanica\estacion-referencia.json, que sacó el propio script), cambia de MDF a cartón en cadena y su
/// SVG de láser pasa la regla Slot; las cajas con dedos no se pisan y la bisagra viva da sus cortes sueltos.
/// </summary>
public sealed class SheetBoxTests
{
    private static readonly string Data = Path.Combine(AppContext.BaseDirectory, "Datos", "estacion", "mecanica");

    private static string N(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static TopoRef Panel(string box, string key) => new() { Feature = box, Role = "sheet-panel", Entity = $"{box}:{key}" };

    /// <summary>La caseta de mecanica.py v2: caja de 186 × 116 × 70 con base de lengüetas pasantes, 7 dedos y tejado a 30°, y los cortes de cada lámina.</summary>
    internal static (PartBuilder B, string Box) Station(double t = 3, string material = "mdf")
    {
        const double L = 186, W = 116, H = 70, ht = W / 2 * 0.57735026918962573;
        var b = new PartBuilder { Context = new PartContext([], t) { MaterialId = material } };
        b.Part.Name = "Caseta";
        string box = b.Add(FeatureKinds.Box, ("length", N(L)), ("width", N(W)), ("height", N(H)), ("fingers", "7"), ("bottom", "plate"),
            ("plateLeft", "75"), ("plateRight", "8"), ("plateFront", "17"), ("plateBack", "17"), ("tabsLong", "3"), ("tabsShort", "2"), ("tabWidth", "20"),
            ("top", "gable"), ("slope", "30"), ("eaveSide", "25"), ("eaveGable", "20"), ("roofTab", "15"),
            ("names", "front=Muro largo 1;back=Muro largo 2;left=Frontón A;right=Frontón B;bottom=Base;roof1=Techo 1;roof2=Techo 2"));
        void Cut(string key, Action<SketchDraw> draw)
        {
            string s = b.Sketch(draw, Panel(box, key));
            b.Add(FeatureKinds.Extrude, ("sketch", s), ("op", "cut"), ("distance", "T"), ("reverse", "true"));
        }
        // Base: el mástil (Ø21,3) y las ranuras de las tres escuadras (8 × T) a 19,7 mm de la cara del tubo.
        Cut("bottom", d =>
        {
            d.Circle(35, 75, 10.65);
            d.Rect(35 + 10.65 + 19.7 - 4, 75 - t / 2, 8, t);
            d.Rect(35 - t / 2, 75 + 10.65 + 19.7 - 4, t, 8);
            d.Rect(35 - t / 2, 75 - 10.65 - 19.7 - 4, t, 8);
        });
        foreach (string wall in new[] { "front", "back" })
            Cut(wall, d => { for (int k = -2; k <= 2; k++) d.Rect(L / 2 + 34 * k - 12, H - 14, 24, 6); });
        Cut("left", d => { d.Circle(W / 2, H + ht * 0.4, 6); d.Circle(W / 2, 30, 6); });
        Cut("right", d => { d.Circle(W / 2, H + ht * 0.4, 6); d.Rect(W / 2 - 7, 4, 14, 10); d.Circle(0.75 * W, 40, 3.5); });
        return (b, box);
    }

    private static double Net(Drawing2D d)
    {
        var areas = d.Polylines.Where(p => p.Layer == Layer.Cut && p.Closed).Select(p => Math.Abs(Geometry2D.Area(p.Vertices)))
            .Concat(d.Circles.Where(c => c.Layer == Layer.Cut).Select(c => Math.PI * c.R * c.R)).OrderDescending().ToList();
        return areas[0] - areas.Skip(1).Sum();
    }

    [OcctFact]
    public void Station_house_comes_out_of_the_generator_with_the_sheets_of_mecanica_py()
    {
        var (b, _) = Station();
        var r = b.Ok();
        var reference = JsonDocument.Parse(File.ReadAllText(Path.Combine(Data, "estacion-referencia.json"))).RootElement.GetProperty("mdf").EnumerateArray().ToList();
        string[] names = ["Base", "Muro largo 1", "Muro largo 2", "Frontón A", "Frontón B", "Techo 1", "Techo 2"];
        Assert.Equal(names.Order(StringComparer.Ordinal), r.Flats.Select(f => f.Name).Order(StringComparer.Ordinal));
        foreach (var name in names)
        {
            var refRow = reference.Single(x => x.GetProperty("name").GetString() == name);
            var flat = r.Flats.Single(f => f.Name == name);
            var (min, max) = flat.Drawing.Bounds();
            Assert.True(Math.Abs(max.X - min.X - refRow.GetProperty("w").GetDouble()) < 0.01 && Math.Abs(max.Y - min.Y - refRow.GetProperty("h").GetDouble()) < 0.01,
                $"{name}: {max.X - min.X:0.###} × {max.Y - min.Y:0.###}");
            double expected = refRow.GetProperty("outer").GetDouble() - refRow.GetProperty("holes").GetDouble(), net = Net(flat.Drawing);
            Assert.True(Math.Abs(net - expected) <= 0.005 * expected, $"{name}: área neta {net:0.##} mm² en vez de {expected:0.##} (± 0,5 %)");
            int cuts = flat.Drawing.Polylines.Count(p => p.Layer == Layer.Cut && p.Closed) + flat.Drawing.Circles.Count(c => c.Layer == Layer.Cut);
            Assert.Equal(refRow.GetProperty("ncut").GetInt32(), cuts);
        }
    }

    /// <summary>La caseta como pieza del montaje, cortada en láser, y lo que exporta Fabricar.</summary>
    private static (FabricationExport Export, MechanicsModel Model) Export(PartBuilder b, PartResult r, string material, double t)
    {
        var m = new MechanicsModel();
        m.PartDefinitions.Add(b.Part);
        m.Parts.Add(new MechPart("M1", "Caseta", PartKind.Modeled) { DefinitionId = b.Part.Id, MaterialId = material, NominalThickness = t, Process = Process.Laser });
        return (new FabricationExport(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()) { Modeled = _ => r }, m);
    }

    [OcctFact]
    public void Station_house_svg_passes_the_slot_rule_and_changes_from_mdf_to_cardboard_in_chain()
    {
        foreach (var (material, t) in new[] { ("mdf", 3.0), ("carton-corrugado-c", 3.3) })
        {
            var (b, box) = Station();
            // El cambio en cadena: la misma pieza con el material de la instancia (T) de cartón; nada más se toca.
            b.Context = new PartContext([], t) { MaterialId = material };
            var r = b.Ok();
            var muro = r.Flats.Single(f => f.Name == "Muro largo 1").Drawing;
            var (min, max) = muro.Bounds();
            Assert.Equal(70 + t, max.Y - min.Y, 6); // la lengüeta baja T
            var fronton = r.Flats.Single(f => f.Name == "Frontón A").Drawing;
            var (fmin, fmax) = fronton.Bounds();
            Assert.Equal(116, fmax.X - fmin.X, 6);

            var (export, _) = Export(b, r, material, t);
            var batch = Assert.Single(export.LaserBatches());
            Assert.Equal((material, t), (batch.MaterialId, batch.Thickness));
            string dir = Path.Combine(Path.GetTempPath(), "unicomp-c5-" + Guid.NewGuid().ToString("N"));
            try
            {
                var files = export.Write(dir).Where(f => f.Path.EndsWith(".svg", StringComparison.Ordinal)).ToList();
                Assert.NotEmpty(files);
                var slots = files.SelectMany(f => SheetImport.FromSvg(File.ReadAllText(f.Path), 0.15)).SelectMany(p => SlotRule.Check(p.Drawing, t))
                    .Where(s => s.Length >= 14.9).ToList();
                // 10 ranuras de lengüeta en la base y 2 por techo, todas de T: juego 0 con la pestaña de T (el kerf lo compensa el SVG).
                Assert.Equal(14, slots.Count);
                Assert.All(slots, s => Assert.True(s.Fits && Math.Abs(s.Width - t) < 1e-3, $"ranura de {s.Width:0.###} en {s.Center}"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            _ = box;
        }
    }

    [OcctFact]
    public void A_clearance_outside_the_slot_rule_goes_amber_and_blocks_the_export()
    {
        var (b, box) = Station();
        b.Set(box, "clearance", "0.3");
        var r = b.Regenerate();
        Assert.Equal(FeatureStatus.Warning, r.Of(box)!.Status);
        Assert.Contains("regla Slot", r.Of(box)!.Message, StringComparison.Ordinal);
        Assert.Contains(Export(b, r, "mdf", 3).Export.Blockers(), x => x.Contains("ámbar", StringComparison.Ordinal));
    }

    [OcctTheory]
    [InlineData("fingers", "fingers")]
    [InlineData("fingers", "open")]
    [InlineData("none", "fingers")]
    public void Finger_jointed_boxes_close_without_overlaps(string bottom, string top)
    {
        var b = new PartBuilder { Context = new PartContext([], 3) };
        string box = b.Add(FeatureKinds.Box, ("length", "120"), ("width", "80"), ("height", "50"), ("bottom", bottom), ("top", top), ("measure", "inner"));
        var r = b.Ok();
        var k = Kernel.Occt;
        int n = k.Count(r.Body!.Shape, SubshapeKind.Solid);
        Assert.Equal(4 + (bottom == "fingers" ? 1 : 0) + (top == "fingers" ? 1 : 0), n);
        // Ninguna pareja de láminas comparte volumen: la suma de volúmenes es la del conjunto unido.
        double sum = PartBuilder.Volume(r);
        Solid? fused = null;
        for (int i = 1; i <= n; i++)
        {
            var s = k.Subshape(r.Body.Shape, SubshapeKind.Solid, i);
            fused = fused is null ? s : k.Combine(BooleanOp.Fuse, fused, s);
        }
        Assert.Equal(sum, k.MassProperties(fused!).Volume, 1e-6 * sum);
        // Medidas interiores: 120 × 80 × 50 entre caras de dentro.
        var bb = k.Bounds(r.Body.Shape);
        Assert.Equal(126, bb.Size.X, 6);
        Assert.Equal(86, bb.Size.Y, 6);
        Assert.Equal(50 + (bottom == "fingers" ? 3 : 0) + (top == "fingers" ? 3 : 0), bb.Size.Z, 6);
        Assert.Contains(r.Of(box)!.Notes, x => x.Contains("dedos de", StringComparison.Ordinal));
    }

    [OcctFact]
    public void The_same_mdf_in_another_thickness_rebuilds_from_the_cache_in_chain()
    {
        // Mismo material y otra T: la caché no puede devolver la caja de 3 mm (nadie escribe «T» en la operación).
        var b = new PartBuilder { Context = new PartContext([], 3) { MaterialId = "mdf" } };
        b.Add(FeatureKinds.Box, ("length", "120"), ("width", "80"), ("height", "50"), ("measure", "inner"));
        Assert.Equal(126, Kernel.Occt.Bounds(b.Ok().Body!.Shape).Size.X, 6);
        b.Context = new PartContext([], 4) { MaterialId = "mdf" };
        var r = b.Ok();
        Assert.True(r.Rebuilt > 0);
        Assert.Equal(128, Kernel.Occt.Bounds(r.Body!.Shape).Size.X, 6);
    }

    [OcctFact]
    public void A_box_too_low_for_three_fingers_says_its_corners_are_butt_joints()
    {
        var b = new PartBuilder { Context = new PartContext([], 3) };
        string box = b.Add(FeatureKinds.Box, ("length", "60"), ("width", "40"), ("height", "8"), ("bottom", "none"));
        Assert.Contains(b.Ok().Of(box)!.Notes, x => x.Contains("a tope, sin dedos", StringComparison.Ordinal));
    }

    [OcctFact]
    public void Living_hinge_cuts_go_to_the_flat_as_single_lines_with_its_radius()
    {
        var b = new PartBuilder { Context = new PartContext([], 3) { Kerf = 0.15 } };
        string box = b.Add(FeatureKinds.Box, ("length", "120"), ("width", "80"), ("height", "60"), ("bottom", "none"));
        string s = b.Sketch(d => d.Rect(30, 10, 60, 40), Panel(box, "front"));
        string hinge = b.Add(FeatureKinds.LivingHinge, ("sketch", s), ("direction", "short"), ("cutLength", "15"), ("gap", "3"), ("pitch", "2"));
        var r = b.Ok();
        var front = r.Flats.Single(f => f.Name == "Frente").Drawing;
        var open = front.Polylines.Where(p => p.Layer == Layer.Cut && !p.Closed).ToList();
        Assert.True(open.Count > 40, $"{open.Count} cortes");
        // Los cortes van a lo alto (el lado corto, 40 mm) y las filas cada 2 mm a lo largo de 60.
        Assert.All(open, p => Assert.Equal(p.Vertices[0].X, p.Vertices[1].X, 6));
        Assert.Equal(30, open.Select(p => Math.Round(p.Vertices[0].X, 6)).Distinct().Count());
        // Las ranuras del sólido no salen como contornos: solo el de la lámina.
        Assert.Single(front.Polylines, p => p.Layer == Layer.Cut && p.Closed);
        Assert.Contains(r.Of(hinge)!.Notes, x => x.Contains("radio mínimo estimado", StringComparison.Ordinal));
    }
}
