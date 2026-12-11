// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using Unicomp.Core.Cad.Kernel;
using Unicomp.Core.Drawings;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;

namespace Unicomp.Core.Tests;

/// <summary>El pulido de los planos de conjunto (M3.6): marcas sin cruces y junto a su pieza, pilas, ISO 6433, lista sin recortes y explosionado legible.</summary>
public partial class DrawingTests
{
    private static readonly Lazy<(DrawingContext Ctx, DrawingPage Page, List<PartsListRow> Rows)> StationSheet = new(() =>
    {
        var ctx = Context(Station!.Value.Mechanics);
        return (ctx, DrawingBuilder.Build(ctx, new DrawingSheet("H9", null)), AssemblyDrawing.PartsList(ctx));
    });

    private static readonly Lazy<(DrawingContext Ctx, DrawingPage Page, List<PartsListRow> Rows)> CarriageSheet = new(() =>
    {
        var ctx = Context(Coins!.Value.Mechanics);
        return (ctx, DrawingBuilder.Build(ctx, new DrawingSheet("H1", null) { Group = "Carro" }), AssemblyDrawing.PartsList(ctx, "Carro"));
    });

    public static TheoryData<string> Sheets => ["estación", "carro"];

    private static (DrawingContext Ctx, DrawingPage Page, List<PartsListRow> Rows) Sheet(string which) => which == "carro" ? CarriageSheet.Value : StationSheet.Value;

    [Theory]
    [MemberData(nameof(Sheets))]
    public void Balloons_sit_next_to_their_part_and_no_leader_crosses_another(string which)
    {
        var (ctx, page, rows) = Sheet(which);
        const double R = AssemblyDrawing.BalloonRadius;
        var balloons = page.Balloons;
        // Una marca por fila con malla, cada número una vez; la que falta (tapada del todo en la vista) lo avisa.
        var numbers = balloons.SelectMany(b => b.Numbers).ToList();
        Assert.Equal(numbers.Count, numbers.Distinct().Count());
        var meshed = rows.Where(r => r.PartIds.Any(id => PartViews.Mesh(ctx, ctx.Model.Parts.First(p => p.Id == id)) is not null)).Select(r => r.Number).ToList();
        Assert.Empty(numbers.Except(meshed));
        foreach (int n in meshed.Except(numbers)) Assert.Contains(page.Warnings, w => w.StartsWith($"La pieza {n} (", StringComparison.Ordinal) && w.Contains("tapada del todo", StringComparison.Ordinal));
        Assert.DoesNotContain(page.Warnings, w => w.Contains("no encontró", StringComparison.Ordinal));
        for (int i = 0; i < balloons.Count; i++)
        {
            var a = balloons[i];
            double length = (a.Target - a.Edge).Length;
            Assert.InRange(length, 2.9, BalloonLayout.Reach);
            // La línea sale del borde del primer círculo y no pasa por los otros de su pila.
            Assert.Equal(R, (a.Edge - a.Centers[0]).Length, 6);
            foreach (var c in a.Centers.Skip(1)) Assert.True(BalloonLayout.SegmentPoint(a.Target, a.Edge, c) >= R - 1e-6, $"la línea de {a.Numbers[0]} pasa por su pila");
            for (int j = 0; j < i; j++)
            {
                var b = balloons[j];
                string pair = $"{string.Join("+", a.Numbers)} y {string.Join("+", b.Numbers)}";
                Assert.True(BalloonLayout.SegmentSegment(a.Target, a.Edge, b.Target, b.Edge) > 0.5, $"se cruzan las líneas de {pair}");
                foreach (var ca in a.Centers)
                {
                    foreach (var cb in b.Centers) Assert.True((ca - cb).Length >= 2 * R + 1 - 1e-6, $"se pisan las marcas {pair}");
                    Assert.True(BalloonLayout.SegmentPoint(b.Target, b.Edge, ca) >= R, $"la línea de {b.Numbers[0]} pasa por la marca {a.Numbers[0]}");
                }
                foreach (var cb in b.Centers) Assert.True(BalloonLayout.SegmentPoint(a.Target, a.Edge, cb) >= R, $"la línea de {a.Numbers[0]} pasa por la marca {b.Numbers[0]}");
            }
        }
        // Tramos cortos: la mitad, a menos de 12 mm de su pieza (antes salían todas de los bordes de la vista).
        var lengths = balloons.Select(b => (b.Target - b.Edge).Length).Order().ToList();
        Assert.True(lengths[lengths.Count / 2] <= 12, $"mediana {lengths[lengths.Count / 2]:0.0} mm");
    }

    [Fact]
    public void Fasteners_of_one_joint_share_a_stacked_balloon_and_tiny_parts_get_an_arrow()
    {
        var (_, page, rows) = StationSheet.Value;
        int Row(string name) => rows.Single(r => r.Name == name).Number;
        // Tornillo, arandela y tuercas del M8 de la punta: una pila de círculos tocándose con una sola línea al tornillo.
        var stack = Assert.Single(page.Balloons, b => b.Numbers.Count > 1);
        Assert.Equal([Row("Tornillo M8 × 60"), Row("Arandela M8"), Row("Tuerca M8")], stack.Numbers);
        for (int i = 1; i < stack.Centers.Count; i++) Assert.Equal(2 * AssemblyDrawing.BalloonRadius, (stack.Centers[i] - stack.Centers[i - 1]).Length, 6);
        // ISO 6433: punta de flecha en el contorno de lo diminuto (los pinchos de Ø3 a 1:5) y punto dentro de lo grande. Los imanes, tapados
        // del todo por el spinner, van sin marca y con aviso: una flecha a su sitio caería sobre el buje.
        Assert.DoesNotContain(page.Balloons, b => b.Numbers.Contains(Row("Imán")));
        Assert.Contains(page.Warnings, w => w.StartsWith($"La pieza {Row("Imán")} (Imán)", StringComparison.Ordinal));
        Assert.True(page.Balloons.Single(b => b.Numbers.Contains(Row("Pincho del rotor"))).Arrow);
        var base0 = page.Balloons.Single(b => b.Numbers.Contains(Row("Base")));
        Assert.False(base0.Arrow);
        Assert.Contains(page.Content.Polylines, p => p.Filled && p.Vertices.Count == 2 && Math.Abs(p.Vertices[0].X - 0.5 - base0.Target.X) < 1e-9);
        var spike = page.Balloons.Single(b => b.Numbers.Contains(Row("Pincho del rotor")));
        Assert.Contains(page.Content.Polylines, p => p.Filled && p.Vertices.Count == 3 && (p.Vertices[0].P - spike.Target).Length < 1e-9);
    }

    [Theory]
    [MemberData(nameof(Sheets))]
    public void Every_leader_ends_unmistakably_on_its_own_part(string which)
    {
        var (_, page, _) = Sheet(which);
        var picks = page.Picks!;
        foreach (var b in page.Balloons)
        {
            // El final cae en un punto de la pieza que se ve (con flecha, en su contorno: el píxel es suyo y el de al lado ya no).
            int owner = picks.OwnerAt(b.Target);
            Assert.True(b.Owners.Contains(owner), $"la línea de {b.Numbers[0]} acaba sobre la pieza {owner}, no sobre la suya");
            if (b.Arrow)
            {
                const double P = PickBuffer.Pixel;
                Assert.True(new[] { new Pt(P, 0), new Pt(-P, 0), new Pt(0, P), new Pt(0, -P) }.Any(d => !b.Owners.Contains(picks.OwnerAt(b.Target + d))),
                    $"la flecha de {b.Numbers[0]} no está en el contorno");
            }
            foreach (var o in page.Balloons.Where(o => !ReferenceEquals(o, b)))
                Assert.True((o.Target - b.Target).Length >= BalloonLayout.TargetGap - 1e-9, $"los finales de {b.Numbers[0]} y {o.Numbers[0]} están a {(o.Target - b.Target).Length:0.0} mm");
        }
    }

    [Fact]
    public void Parts_list_rows_take_their_names_and_standards_from_the_catalogue()
    {
        var (_, _, rows) = StationSheet.Value;
        PartsListRow Row(string name) => rows.Single(r => r.Name == name);
        // Antes: «Imán 1» con la norma «S» (el principio del id S-05-03-N), «Tuerca M8 1» y la norma «DIN933» sin espacio.
        Assert.Equal((3, "NdFeB N42"), (Row("Imán").Quantity, Row("Imán").Material));
        Assert.Equal((5, "DIN 934 / ISO 4032"), (Row("Tuerca M8").Quantity, Row("Tuerca M8").Material));
        Assert.Equal("DIN 933 / ISO 4017", Row("Tornillo M8 × 60").Material);
        Assert.Equal("ISO 15", Row("Rodamiento del spinner").Material);
        Assert.DoesNotContain(rows, r => r.Name.EndsWith(" 1", StringComparison.Ordinal) && r.Quantity > 1);
        // Las piezas iguales van juntas; si otra fila comparte el nombre, la de las iguales dice cuáles.
        Assert.Equal(3, Row("Pincho del rotor").Quantity);
        Assert.Equal(3, Row("Pincho del abrigo").Quantity);
        Assert.Equal(6, Row("Plato 2 a 7").Quantity);
        Assert.Equal((1, "Objeto de uso"), (Row("Plato 1").Quantity, Row("Plato 1").Material));
        Assert.StartsWith("Media pelota de ping-pong", Row("Cúpula del difusor").Designation, StringComparison.Ordinal);

        var carriage = CarriageSheet.Value.Rows;
        Assert.Equal(4, carriage.Single(r => r.Name == "Tuerca M3").Quantity);
        Assert.StartsWith("Acero", carriage.Single(r => r.Name == "Rueda loca de bola").Material, StringComparison.Ordinal);
        Assert.Equal("ISO 15", carriage.Single(r => r.Name == "Rodamiento 623ZZ").Material);
    }

    [Fact]
    public void Parts_list_quantities_match_the_bill_of_materials()
    {
        foreach (var m in new[] { Station.Value.Mechanics, Coins.Value.Mechanics })
        {
            var ctx = Context(m);
            var rows = AssemblyDrawing.PartsList(ctx);
            var bom = MechanicsBom.Build(m, ctx.Materials, ctx.Commercials);
            var parts = m.Parts.DistinctBy(p => p.Id).ToDictionary(p => p.Id);
            int Rows(Func<MechPart, bool> kind) => rows.Where(r => r.PartIds.Count > 0 && kind(parts[r.PartIds[0]])).Sum(r => r.Quantity);
            Assert.Equal(bom.Where(l => l.Group == "Láminas").Sum(l => l.Quantity), Rows(p => p.Kind == PartKind.Sheet && p.MaterialId is not null && p.Profile is not null));
            Assert.Equal(bom.Where(l => l.Group == "Perfiles").Sum(l => l.Quantity), Rows(p => p.Kind == PartKind.Stock));
            foreach (var line in bom.Where(l => l.Group == "Comerciales"))
                Assert.Equal(line.Quantity, rows.Where(r => r.Designation == line.Name).Sum(r => r.Quantity));
            Assert.Equal(m.Parts.Sum(p => p.Quantity), rows.Sum(r => r.Quantity));
        }
        // Los 96 aros separadores, en una fila con su cantidad.
        Assert.Equal(96, StationSheet.Value.Rows.Single(r => r.Name == "Aro separador").Quantity);
    }

    [Theory]
    [MemberData(nameof(Sheets))]
    public void The_parts_list_wraps_instead_of_cutting_text(string which)
    {
        var (_, page, rows) = Sheet(which);
        var table = AssemblyDrawing.Compose(rows);
        Assert.Equal(TitleBlock.Width, table.Widths.Sum(), 6);
        Assert.Equal(rows.Count + 1, table.Cells.Count);
        string[] Texts(PartsListRow r) => [r.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Name, r.Material, r.Designation];
        for (int i = 0; i < rows.Count; i++)
            for (int c = 0; c < table.Widths.Count; c++)
            {
                var lines = table.Cells[i + 1][c];
                Assert.All(lines, l => Assert.True(AssemblyDrawing.TextWidth(l) <= table.Widths[c] - 3 + 1e-6, $"«{l}» no cabe en {table.Widths[c]:0.0} mm"));
                Assert.Equal(string.Join(' ', Texts(rows[i])[c].Split(' ', StringSplitOptions.RemoveEmptyEntries)), string.Join(' ', lines));
            }
        Assert.DoesNotContain(page.Content.Texts, t => t.Value.Contains('…', StringComparison.Ordinal));
        Assert.Equal(AssemblyDrawing.TableHeight(rows), table.Heights.Sum(), 6);
    }

    [Fact]
    public void The_carriage_parts_list_shares_its_width_so_few_rows_wrap()
    {
        // Antes el nombre más largo («Pasacables de goma de 8 mm») fijaba su columna y «PLA impreso (…)» se partía en las 27 impresas.
        var table = AssemblyDrawing.Compose(CarriageSheet.Value.Rows);
        int split = table.Cells.Skip(1).Count(r => r.Max(l => l.Count) > 1);
        Assert.True(split <= 5, $"{split} filas partidas");
    }

    [Fact]
    public void Parts_list_names_read_as_names_and_printed_parts_cite_their_drawing()
    {
        var co = Coins.Value.Mechanics;
        var rows = CarriageSheet.Value.Rows;
        Assert.DoesNotContain(rows, r => r.Name.Contains('_', StringComparison.Ordinal) || char.IsLower(r.Name[0]));
        Assert.Contains(rows, r => r.Name == "Pared cuna izq");
        // Con su plano de pieza numerado, la designación es ese número (ISO 7573); sin él, lo de siempre.
        var wall = co.Parts.Single(p => p.Name == "pared_cuna_izq");
        var numbered = new MechanicsModel
        {
            Materials = co.Materials, Parts = co.Parts, Bodies = co.Bodies, Joints = co.Joints, PartDefinitions = co.PartDefinitions,
            Sheets = [.. co.Sheets, new DrawingSheet("H99", wall.Id) { Fields = new TitleBlockFields { Number = "UC-M-07" } }],
        };
        var again = AssemblyDrawing.PartsList(Context(numbered), "Carro");
        Assert.Equal("Plano UC-M-07", again.Single(r => r.Name == "Pared cuna izq").Designation);
        Assert.Equal("Impresa (STL en el .unicomp)", again.Single(r => r.Name == "Pared cuna der").Designation);
    }

    [Fact]
    public void Auto_explosion_spacing_grows_with_the_parts_and_clears_shafts()
    {
        Assert.Equal(30, ExplodedView.Spacing(65));
        Assert.Equal(50, ExplodedView.Spacing(269));
        Assert.Equal(70, ExplodedView.Spacing(400));
        var m = Station.Value.Mechanics;
        var boxes = AssemblyDrawing.Boxes(Context(m));
        string Id(string name) => m.Parts.First(p => p.Name == name).Id;
        // Lo guardado en la guía es lo que da Auto (el 3D y el plano leen esos pasos, D-001).
        var step = m.Explode.Single(s => s.From == "J14");
        double clearance = boxes[Id("Tornillo M8 × 60")].Max.Y - boxes[Id("Rodamiento del spinner")].Min.Y;
        Assert.Equal(30 + Math.Ceiling(clearance), step.Distance, 6);
        Assert.Equal(50, m.Explode.Single(s => s.From == "J1").Distance, 6);
        // Explosionado, el rotor queda por encima de la punta del M8, no ensartado en ella.
        var offsets = ExplodedView.Offsets(m);
        double Y(string name, bool max) => (max ? boxes[Id(name)].Max.Y : boxes[Id(name)].Min.Y) + offsets.GetValueOrDefault(Id(name)).Y;
        Assert.True(Y("Rodamiento del spinner", false) > Y("Tornillo M8 × 60", true) + 29);
        // Sin cajas, como antes: la separación dada en todos los pasos.
        var centers = ExplodedView.Centers(m, MechanicsLibraryTests.Commercials());
        Assert.All(ExplodedView.Auto(m, centers), s => Assert.Equal(30, s.Distance));
    }

    [Fact]
    public void Hole_callouts_keep_their_text_off_the_part()
    {
        var co = Coins.Value.Mechanics;
        var node = co.Parts.First(p => p.Kind == PartKind.Imported && p.Group == "Estructura: nodos");
        var page = DrawingBuilder.Build(Context(co), new DrawingSheet("H3", node.Id));
        var callouts = page.Dimensions.Where(d => d.Kind is DimensionKind.Diameter or DimensionKind.Radius).ToList();
        Assert.NotEmpty(callouts);
        // Ni la pieza ni las líneas de cota y auxiliares de las otras cotas (capa fina): el «2× Ø4,4» quedaba pegado a la auxiliar de la 43,2.
        var drawn = page.Content.Polylines.Where(p => p.Layer is Layer.Visible or Layer.Hidden or Layer.Thin).SelectMany(p => Enumerable.Range(0, p.SegmentCount).Select(p.Segment)).ToList();
        foreach (var d in callouts)
        {
            var (min, max) = page.DimensionBoxes[d.Id];
            bool Inside(Pt p) => p.X > min.X && p.X < max.X && p.Y > min.Y && p.Y < max.Y;
            // Su propia línea de referencia y su raya bajo el texto salen del codo, una esquina de abajo de la caja.
            bool OnEdge(Pt p) => Math.Abs(p.Y - min.Y) < 1e-6 && (Math.Abs(p.X - min.X) < 1e-6 || Math.Abs(p.X - max.X) < 1e-6);
            Pt[] corners = [min, new(max.X, min.Y), max, new(min.X, max.Y)];
            foreach (var (a, b) in drawn.Where(s => !OnEdge(s.A.P) && !OnEdge(s.B.P)))
                Assert.False(Inside(a.P) || Inside(b.P) || Enumerable.Range(0, 4).Any(k => BalloonLayout.SegmentSegment(a.P, b.P, corners[k], corners[(k + 1) % 4]) < 1e-9),
                    $"el texto {d.Text()} pisa la línea {a.P}–{b.P}");
        }
    }
}
