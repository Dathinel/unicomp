// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Numerics;
using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Serialization;
using Unicomp.Core.Drawings;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

public partial class DrawingTests
{
    /// <summary>Aparta una sola pieza 5 m en +x: lo que hará el explosionado de C4 por el eje de su unión.</summary>
    private sealed class Pull(string partId) : IExplodedLayout
    {
        public Vector3 Offset(MechPart part, int copy) => part.Id == partId ? new Vector3(5000, 0, 0) : Vector3.Zero;
    }

    [Fact]
    public void The_station_assembly_drawing_has_a_parts_list_and_one_balloon_per_reference()
    {
        var m = Station.Value.Mechanics;
        var ctx = Context(m);
        var rows = AssemblyDrawing.PartsList(ctx);
        // Una fila por referencia: las comerciales por su id y las demás por pieza, con las iguales juntas (los tres pinchos del rotor, los platos 2 a 7).
        Assert.Equal(m.Parts.Select(p => p.Id).Order(StringComparer.Ordinal), rows.SelectMany(r => r.PartIds).Order(StringComparer.Ordinal));
        Assert.Equal(m.Parts.Sum(p => p.Quantity), rows.Sum(r => r.Quantity));
        Assert.Equal(Enumerable.Range(1, rows.Count), rows.Select(r => r.Number));

        var page = DrawingBuilder.Build(ctx, new DrawingSheet("H9", null));
        Assert.Equal("Plano de conjunto", page.Title.DocumentType);
        // Un globo de Ø10 por referencia con geometría, con su número dentro.
        int balloons = page.Content.Circles.Count(c => c.Layer == Layer.Thin && Math.Abs(c.R - AssemblyDrawing.BalloonRadius) < 1e-9);
        // Una por referencia con malla, salvo las tapadas del todo en la isométrica (los imanes), que lo avisan.
        Assert.Equal(rows.Count(r => r.PartIds.Any(id => PartViews.Mesh(ctx, m.Parts.First(p => p.Id == id)) is not null) && !Hidden(page, r)), balloons);
        foreach (var h in new[] { "N.º", "Cant.", "Nombre", "Material o norma", "Designación" }) Assert.Contains(page.Content.Texts, t => t.Value == h);
        var (fx, fy, fw, fh) = SheetFormat.Frame(page.Paper);
        var v = Assert.Single(page.Views);
        Assert.True(v.Min.X >= fx && v.Max.X <= fx + fw && v.Min.Y >= fy && v.Max.Y <= fy + fh, $"{page.Paper} {page.Scale} {v}");
        // Ni la vista ni los globos pisan la lista de piezas ni el cajetín, y los globos quedan dentro del recuadro.
        double tx0 = fx + fw - TitleBlock.Width, ty1 = fy + TitleBlock.Height + AssemblyDrawing.TableHeight(rows);
        bool InTable(double x0, double y0, double x1, double y1) => x1 > tx0 && x0 < fx + fw && y0 < ty1 && y1 > fy;
        Assert.False(InTable(v.Min.X, v.Min.Y, v.Max.X, v.Max.Y), $"la vista {v} pisa la lista de piezas");
        foreach (var c in page.Content.Circles.Where(c => c.Layer == Layer.Thin && Math.Abs(c.R - AssemblyDrawing.BalloonRadius) < 1e-9))
        {
            Assert.True(c.X - c.R >= fx && c.X + c.R <= fx + fw && c.Y - c.R >= fy && c.Y + c.R <= fy + fh, $"globo fuera del recuadro en ({c.X}, {c.Y})");
            Assert.False(InTable(c.X - c.R, c.Y - c.R, c.X + c.R, c.Y + c.R), $"globo sobre la lista de piezas en ({c.X}, {c.Y})");
        }

        // Contra la interfaz del explosionado: apartar una pieza agranda la isométrica.
        var wide = AssemblyDrawing.Build(ctx, new DrawingSheet("H9", null) { Scale = page.Scale, Paper = page.Paper }, new Pull(m.Parts.First(p => p.Kind == PartKind.Sheet).Id));
        Assert.True(wide.Views[0].Max.X - wide.Views[0].Min.X > v.Max.X - v.Min.X + 1000 * page.Scale);
    }

    private static int Balloons(DrawingPage page) => page.Content.Circles.Count(c => c.Layer == Layer.Thin && Math.Abs(c.R - AssemblyDrawing.BalloonRadius) < 1e-9);

    private static bool Hidden(DrawingPage page, PartsListRow r) =>
        page.Warnings.Any(w => w.Contains("tapada del todo", StringComparison.Ordinal) && w.Contains($" {r.Number} (", StringComparison.Ordinal));

    /// <summary>Lo que piden los dos planos de M3.6: globos dentro del recuadro y fuera de la lista de piezas, una marca por referencia con malla.</summary>
    private static void AssertLaidOut(DrawingContext ctx, DrawingPage page, List<PartsListRow> rows)
    {
        var (fx, fy, fw, fh) = SheetFormat.Frame(page.Paper);
        double tx0 = fx + fw - TitleBlock.Width, ty1 = fy + TitleBlock.Height + AssemblyDrawing.TableHeight(rows);
        bool InTable(double x0, double y0, double x1, double y1) => x1 > tx0 && x0 < fx + fw && y0 < ty1 && y1 > fy;
        var v = Assert.Single(page.Views);
        Assert.True(v.Min.X >= fx && v.Max.X <= fx + fw && v.Min.Y >= fy && v.Max.Y <= fy + fh, $"{page.Paper} {page.Scale} {v}");
        Assert.False(InTable(v.Min.X, v.Min.Y, v.Max.X, v.Max.Y), $"la vista {v} pisa la lista de piezas");
        foreach (var c in page.Content.Circles.Where(c => c.Layer == Layer.Thin && Math.Abs(c.R - AssemblyDrawing.BalloonRadius) < 1e-9))
        {
            Assert.True(c.X - c.R >= fx && c.X + c.R <= fx + fw && c.Y - c.R >= fy && c.Y + c.R <= fy + fh, $"globo fuera del recuadro en ({c.X}, {c.Y})");
            Assert.False(InTable(c.X - c.R, c.Y - c.R, c.X + c.R, c.Y + c.R), $"globo sobre la lista de piezas en ({c.X}, {c.Y})");
        }
        Assert.Equal(rows.Count(r => r.PartIds.Any(id => PartViews.Mesh(ctx, ctx.Model.Parts.First(p => p.Id == id)) is not null) && !Hidden(page, r)), Balloons(page));
        foreach (var r in rows) Assert.Contains(page.Content.Texts, t => t.Value == r.Number.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_station_assembly_drawing_is_exploded_with_the_steps_of_the_assembly()
    {
        var m = Station.Value.Mechanics;
        Assert.NotEmpty(m.Explode);
        var ctx = Context(m);
        var sheet = new DrawingSheet("H9", null);
        var page = DrawingBuilder.Build(ctx, sheet);
        Assert.StartsWith("explosionado del montaje", page.Explosion, StringComparison.Ordinal);
        var rows = AssemblyDrawing.PartsList(ctx);
        AssertLaidOut(ctx, page, rows);

        // Lo que aparta es exactamente ExplodedView.Offsets (el mismo explosionado que el 3D, D-001), con su trayectoria por bloque.
        var boxes = new Dictionary<string, (Point3d, Point3d)>();
        var layout = ModelExplodedLayout.For(m, [.. m.Parts.Select(p => p.Id)], boxes);
        Assert.False(layout.Derived);
        var offsets = ExplodedView.Offsets(m);
        Assert.Equal(offsets.Count, layout.Offsets.Count);
        foreach (var (id, d) in offsets) Assert.Equal(d, layout.Offsets[id]);
        var rotor = m.Parts.First(p => p.Group == "Rotor");
        var o = layout.Offset(rotor, 0);
        Assert.True(o.Length() > 1, "el rotor no sale");
        int blocks = offsets.Values.Select(d => (Math.Round(d.X, 1), Math.Round(d.Y, 1), Math.Round(d.Z, 1))).Distinct().Count(d => Math.Sqrt(d.Item1 * d.Item1 + d.Item2 * d.Item2 + d.Item3 * d.Item3) > 1);
        // Explosionado (con la separación por defecto), la vista ocupa más que armada a la misma escala, y lleva las trayectorias (el cajetín tiene sus dos ejes del símbolo).
        var together = AssemblyDrawing.Build(ctx, sheet with { Scale = page.Scale, Paper = page.Paper }, Unexploded.Instance);
        int trails = page.Content.Polylines.Count(p => p.Layer == Layer.Center) - together.Content.Polylines.Count(p => p.Layer == Layer.Center);
        Assert.InRange(trails, 1, blocks);
        Assert.EndsWith($"{trails} trayectorias", page.Explosion, StringComparison.Ordinal);
        double W(DrawingPage p) => p.Views[0].Max.X - p.Views[0].Min.X;
        double H(DrawingPage p) => p.Views[0].Max.Y - p.Views[0].Min.Y;
        Assert.True(W(page) * H(page) > 1.05 * W(together) * H(together), $"{W(page)}×{H(page)} frente a {W(together)}×{H(together)}");
    }

    [Fact]
    public void The_coin_carriage_assembly_drawing_has_only_its_parts_and_a_derived_explosion()
    {
        var m = Coins.Value.Mechanics;
        Assert.Contains("Carro", AssemblyDrawing.Subassemblies(m));
        Assert.Contains("Maqueta", AssemblyDrawing.Subassemblies(m));
        var ctx = Context(m);
        var carriage = m.Parts.Where(p => p.Group.StartsWith("Carro:", StringComparison.Ordinal)).ToList();
        Assert.True(carriage.Count > 20);
        var rows = AssemblyDrawing.PartsList(ctx, "Carro");
        Assert.Equal(carriage.Sum(p => p.Quantity), rows.Sum(r => r.Quantity));
        Assert.All(rows.SelectMany(r => r.PartIds), id => Assert.StartsWith("Carro:", m.Parts.First(p => p.Id == id).Group, StringComparison.Ordinal));

        var sheet = new DrawingSheet("H1", null) { Group = "Carro" };
        var page = DrawingBuilder.Build(ctx, sheet);
        Assert.Equal("Carro", page.Title.Title);
        Assert.Equal("Plano de conjunto", page.Title.DocumentType);
        // El montaje no tiene pasos para el carro: se derivan (sus dos rodamientos por su eje y el resto en radial por grupos).
        Assert.StartsWith("explosionado derivado", page.Explosion, StringComparison.Ordinal);
        AssertLaidOut(ctx, page, rows);

        // Ningún grupo apartado en radial queda tocando la base ni otro grupo (lo que sale por sus uniones se separa por su eje).
        var boxes = AssemblyDrawing.Boxes(ctx, "Carro");
        var layout = ModelExplodedLayout.For(m, [.. carriage.Select(p => p.Id)], boxes);
        Assert.True(layout.Derived);
        var radial = layout.Steps.Where(s => s.Id.StartsWith('R')).ToList();
        Assert.True(radial.Count >= 3, $"{radial.Count} grupos en radial");
        var moved = radial.Select(s => Box(s.Parts.Where(boxes.ContainsKey).Select(id => boxes[id]), Vec.Scale(Vec.Normalize(s.Direction), s.Distance))).ToList();
        var still = carriage.Where(p => boxes.ContainsKey(p.Id) && !layout.Offsets.ContainsKey(p.Id)).Select(p => boxes[p.Id]).ToList();
        Assert.NotEmpty(still);
        var baseBox = Box(still, default);
        for (int i = 0; i < moved.Count; i++)
        {
            Assert.False(Touch(moved[i], baseBox), $"{radial[i].Name} sigue tocando la base");
            for (int j = 0; j < i; j++) Assert.False(Touch(moved[i], moved[j]), $"{radial[i].Name} toca a {radial[j].Name}");
        }
    }

    private static (Point3d Min, Point3d Max) Box(IEnumerable<(Point3d Min, Point3d Max)> boxes, Point3d shift)
    {
        var list = boxes.ToList();
        return (Vec.Add(new Point3d(list.Min(b => b.Min.X), list.Min(b => b.Min.Y), list.Min(b => b.Min.Z)), shift),
            Vec.Add(new Point3d(list.Max(b => b.Max.X), list.Max(b => b.Max.Y), list.Max(b => b.Max.Z)), shift));
    }

    private static bool Touch((Point3d Min, Point3d Max) a, (Point3d Min, Point3d Max) b) =>
        a.Min.X < b.Max.X && b.Min.X < a.Max.X && a.Min.Y < b.Max.Y && b.Min.Y < a.Max.Y && a.Min.Z < b.Max.Z && b.Min.Z < a.Max.Z;

    [Fact]
    public void Radial_explosion_moves_each_group_clear_of_the_base_and_of_the_others()
    {
        var m = new MechanicsModel();
        var boxes = new Dictionary<string, (Point3d Min, Point3d Max)>
        {
            ["base"] = (new(0, 0, 0), new(100, 20, 60)),
            ["a1"] = (new(10, 5, 10), new(30, 25, 30)),
            ["a2"] = (new(30, 5, 10), new(40, 25, 30)),
            ["b"] = (new(45, 5, 20), new(55, 30, 40)),
            ["c"] = (new(95, 5, 20), new(130, 15, 40)),
        };
        foreach (var (id, group) in new[] { ("base", "Chasis"), ("a1", "Cuna"), ("a2", "Cuna"), ("b", ""), ("c", "Motor") })
            m.Parts.Add(new MechPart(id, id, PartKind.Imported) { Group = group });
        var steps = ExplodedView.Radial(m, boxes, [.. boxes.Keys], spacing: 10);
        Assert.Equal(3, steps.Count);
        Assert.DoesNotContain(steps, s => s.Parts.Contains("base"));
        Assert.Equal(["a1", "a2"], steps.Single(s => s.Name == "Cuna").Parts);
        // El motor sale de lado (+x), por la recta entre centros; los dos de dentro, que no se pisan.
        Assert.True(steps.Single(s => s.Name == "Motor").Direction.X > 0.9);
        var placed = steps.Select(s => Box(s.Parts.Select(id => boxes[id]), Vec.Scale(Vec.Normalize(s.Direction), s.Distance))).ToList();
        foreach (var b in placed) Assert.False(Touch(b, boxes["base"]));
        for (int i = 0; i < placed.Count; i++)
            for (int j = 0; j < i; j++) Assert.False(Touch(placed[i], placed[j]), $"{steps[i].Name} toca a {steps[j].Name}");
        // Solo lo pedido: sin «c», el motor se queda.
        Assert.DoesNotContain(ExplodedView.Radial(m, boxes, ["base", "a1", "a2", "b"], 10), s => s.Parts.Contains("c"));
    }

    [Fact]
    public void Subassembly_sheets_are_validated_and_saved_in_montaje_json()
    {
        var a = new Assembly();
        a.Mechanics.Parts.Add(new MechPart("P1", "Chasis", PartKind.Imported) { Group = "Carro: chasis" });
        a.Mechanics.Parts.Add(new MechPart("P2", "Cuna", PartKind.Imported) { Group = "Carro: cuna" });
        a.Mechanics.Parts.Add(new MechPart("P3", "Base", PartKind.Imported) { Group = "Maqueta" });
        a.Mechanics.Sheets.Add(new DrawingSheet("H1", null));
        a.Mechanics.Sheets.Add(new DrawingSheet("H2", null) { Group = "Carro" });
        string json = AssemblyJson.Write(a);
        Assert.Contains("\"group\": \"Carro\"", json, StringComparison.Ordinal);
        Assert.Equal("Carro", AssemblyJson.Read(json).Mechanics.Sheets[1].Group);
        Assert.Equal(json, AssemblyJson.Write(AssemblyJson.Read(json)));
        Assert.True(AssemblyDrawing.InScope(a.Mechanics.Parts[1], "Carro"));
        Assert.False(AssemblyDrawing.InScope(a.Mechanics.Parts[2], "Carro"));
        Assert.False(AssemblyDrawing.InScope(new MechPart("P4", "x", PartKind.Imported) { Group = "Carrocería" }, "Carro"));
        Assert.Equal(["Carro"], AssemblyDrawing.Subassemblies(a.Mechanics));
        // Dos del mismo subconjunto, un grupo en el plano de una pieza o vacío: no valen.
        a.Mechanics.Sheets.Add(new DrawingSheet("H3", null) { Group = "Carro" });
        Assert.Contains("subconjunto Carro", a.Mechanics.SheetProblem(), StringComparison.Ordinal);
        a.Mechanics.Sheets[2] = new DrawingSheet("H3", "P1") { Group = "Carro" };
        Assert.Contains("group", a.Mechanics.SheetProblem(), StringComparison.Ordinal);
        a.Mechanics.Sheets[2] = new DrawingSheet("H3", null) { Group = " " };
        Assert.Contains("group", a.Mechanics.SheetProblem(), StringComparison.Ordinal);
        Assert.Throws<System.Text.Json.JsonException>(() => AssemblyJson.Read(AssemblyJson.Write(a)));
    }

    [Fact]
    public void The_whole_assembly_parts_list_has_the_electronic_bodies_by_their_component()
    {
        var m = Station.Value.Mechanics;
        var withBodies = MechanicsAlternatives.Clone(m);
        withBodies.Bodies.AddRange([new MechBody("KY1"), new MechBody("U1"), new MechBody("U2")]);
        var circuit = new Circuit.Circuit { Components = [new("KY1", "KY-024"), new("U1", "ESP32-DevKitC"), new("U2", "ESP32-DevKitC")] };
        var ctx = new DrawingContext { Model = withBodies, Materials = MechanicsLibraryTests.Materials(), Commercials = MechanicsLibraryTests.Commercials(), Circuit = circuit };
        var rows = AssemblyDrawing.PartsList(ctx);
        var esp = rows.Single(r => r.Name == "ESP32-DevKitC");
        Assert.Equal((2, "U1, U2"), (esp.Quantity, esp.Designation));
        Assert.Equal(1, rows.Single(r => r.Name == "KY-024").Quantity);
        Assert.Equal(AssemblyDrawing.PartsList(Context(m)).Count + 2, rows.Count);
        Assert.Empty(esp.PartIds);
        // En un subconjunto no van (no tienen grupo).
        Assert.DoesNotContain(AssemblyDrawing.PartsList(ctx, "Rotor"), r => r.Name == "ESP32-DevKitC");
    }
}
