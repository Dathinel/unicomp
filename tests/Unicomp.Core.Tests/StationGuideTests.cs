// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Globalization;
using System.Text.RegularExpressions;
using Unicomp.Core.Circuit;
using Unicomp.Core.Editor;
using Unicomp.Core.Guides;
using Unicomp.Core.Layout3D;
using Unicomp.Core.Nets;
using Unicomp.Core.Sync;
using Unicomp.Core.Warnings;
using Xunit.Abstractions;

namespace Unicomp.Core.Tests;

/// <summary>
/// La guía de serie de la estación meteorológica (guias\estacion-meteorologica.json) rejugada de punta a punta solo con lo que ofrece el
/// panel («Colocar», cablear, «Ajustar», «Medir», «Siguiente»): termina sin pasos pendientes, cada etapa deja las dos vistas
/// coherentes, cada medida cae en lo de ngspice y Proteus (simulacion\proteus\ESPERADO.md) y las redes son las de manual_armado\layout.js.
/// </summary>
public class StationGuideTests(ITestOutputHelper output)
{
    private static string GuidePath => Path.Combine(StudentTestSupport.Root, "guias", "estacion-meteorologica.json");

    // Las redes de manual_armado/layout.js (NETS) con los nombres de pin de Unicomp.
    private static readonly Dictionary<string, string[]> LayoutNets = new(StringComparer.Ordinal)
    {
        ["5V"] = ["M1.5V", "U1.8", "CD1.1"],
        ["3V3"] = ["M1.3V3", "RT2.2", "RM1.2", "RL2.2", "J1.1", "NTC1.1", "J3.1", "M3.+", "J4.1", "M2.VDD", "M4.VCC", "CE1.+", "CE2.1"],
        ["GND"] = ["M1.GND", "M1.GND_2", "U1.4", "CD1.2", "RT1.2", "RT3.2", "RD2.2", "CF1.2", "RL1.2", "RD4.2", "CF2.2", "RM2.2", "J3.2", "M3.G", "J4.2", "M2.GND", "M4.GND", "CE1.-", "CE2.2"],
        ["VNTC"] = ["U1.3", "RT1.1", "J1.2", "NTC1.2"],
        ["NA"] = ["U1.2", "RT2.1", "RT3.1", "RT4.2"],
        ["OUTA"] = ["U1.1", "RT4.1", "RD1.1"],
        ["T32"] = ["RD1.2", "RD2.1", "CF1.1", "M1.G32"],
        ["L3V"] = ["RL2.1", "J2.1", "LDR1.1"],
        ["VLDR"] = ["U1.5", "RL1.1", "J2.2", "LDR1.2"],
        ["OUTB"] = ["U1.7", "U1.6", "RD3.1"],
        ["L33"] = ["RD3.2", "RD4.1", "CF2.1", "M1.G33"],
        ["MON"] = ["RM1.1", "RM2.1", "M1.G35"],
        ["AO"] = ["J3.3", "M3.AO", "M1.G34"],
        ["DO"] = ["J3.4", "M3.DO", "M1.G27", "RH1.1"],
        ["KYIN"] = ["RH1.2", "M3.CURSOR"],
        ["SDA"] = ["J4.3", "M2.SDA", "M1.G21"],
        ["SCL"] = ["J4.4", "M2.SCL", "M1.G22"],
        ["SCK"] = ["M1.G18", "M4.SCK"],
        ["MISO"] = ["M1.G19", "M4.MISO"],
        ["MOSI"] = ["M1.G23", "M4.MOSI"],
        ["CE"] = ["M1.G16", "M4.CE"],
        ["CSN"] = ["M1.G17", "M4.CSN"],
    };

    [Fact]
    public void The_station_guide_validates_against_the_test_catalog()
    {
        Assert.Empty(GuideValidator.Validate(File.ReadAllText(GuidePath), StudentTestSupport.ExportedCatalog()));
        var guide = GuideJson.ReadFile(GuidePath);
        Assert.Equal(2, guide.Version);
        Assert.Equal(9, guide.Steps.Count(s => s.Stage is not null));
        Assert.All(guide.Steps.Where(s => s.Stage is not null).Skip(1), s => Assert.True(guide.Steps.Take(guide.Steps.IndexOf(s)).Last().Kind is GuideStepKind.Measure or GuideStepKind.Check or GuideStepKind.Set, $"«{s.Stage}» empieza sin cerrar la anterior."));

        // Las letras ya son las del manual: ningún texto puede mandar a espejarlas.
        Assert.All(guide.Steps.SelectMany(s => new[] { s.Text, s.Explanation }).Append(guide.Description), text =>
        {
            Assert.DoesNotContain("al revés que el manual", text ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("su fila a es", text ?? "", StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>
    /// La guía y el manual web dicen la misma letra para el mismo hueco (la de la serigrafía de Protoboard_830: a junto a los rieles de abajo):
    /// cada pieza y cada cable en los mismos huecos que layout.js. Los rieles no cuentan: el manual los numera por la columna más cercana.
    /// </summary>
    [StationLayoutFact]
    public void The_station_guide_uses_the_same_holes_as_the_web_manual()
    {
        string layout = File.ReadAllText(StationLayoutFactAttribute.LayoutPath);
        var guide = GuideJson.ReadFile(GuidePath);
        static bool OnStrip(string hole) => Regex.IsMatch(hole, "^[a-j][0-9]+$");

        var manual = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (Match m in Regex.Matches(layout, @"\b[RCJ]\('(\w+)'[^\n]*?\)"))
        {
            manual[m.Groups[1].Value] = [.. Regex.Matches(m.Value, "'([a-j][0-9]+)'").Select(h => h.Groups[1].Value)];
        }

        manual["U1"] = ["e" + Regex.Match(layout, @"dip\('U1', 8, (\d+)").Groups[1].Value];
        var places = guide.Steps.Where(s => s.Kind == GuideStepKind.Place && s.SuggestedHole is not null).ToList();
        Assert.Equal(20, places.Count);
        foreach (var place in places)
        {
            Assert.True(manual.TryGetValue(place.Reference!, out var holes), $"{place.Reference} no está en layout.js.");
            Assert.Equal(holes[0], place.SuggestedHole);
            if (place.EndHole is { } end && OnStrip(end)) Assert.Contains(end, holes);
        }

        static List<string> StripEnds(IEnumerable<string> ends) => [.. ends.Where(OnStrip).Order(StringComparer.Ordinal)];
        var manualWires = Regex.Matches(layout, @"\bW\('\w+', '\w+', '([^']+)', '([^']+)'").SelectMany(m => new[] { m.Groups[1].Value, m.Groups[2].Value });
        var guideWires = guide.Steps.Where(s => s.Kind == GuideStepKind.Connect).SelectMany(s => new[] { s.From!, s.To! });
        Assert.Equal(StripEnds(manualWires), StripEnds(guideWires));

        // Cada cable con un extremo en las tiras: el mismo otro extremo (el riel del manual se cuenta por la columna de al lado) y el color de la tabla del manual.
        string html = File.ReadAllText(Path.Combine(Path.GetDirectoryName(StationLayoutFactAttribute.LayoutPath)!, "index.html"));
        var colorName = Regex.Matches(Regex.Match(html, @"const COLOR_NAME = \{(.*?)\};", RegexOptions.Singleline).Groups[1].Value, @"'?(\w+)'?: '([^']+)'").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
        var rails = new Dictionary<string, string>(StringComparer.Ordinal) { ["T+"] = "top+", ["T-"] = "top-", ["B+"] = "bot+", ["B-"] = "bot-" };
        var board = new Breadboard(BreadboardKind.Points830);
        var connects = guide.Steps.Where(s => s.Kind == GuideStepKind.Connect).ToList();
        int compared = 0;
        foreach (Match w in Regex.Matches(layout, @"\bW\('(\w+)', '(\w+)', '([^']+)', '([^']+)'"))
        {
            string id = w.Groups[1].Value, a = w.Groups[3].Value, b = w.Groups[4].Value;
            if (!OnStrip(a) && !OnStrip(b)) continue;
            (string strip, string other) = OnStrip(a) ? (a, b) : (b, a);
            var step = Assert.Single(connects, s => s.From == strip || s.To == strip);
            string guideOther = step.From == strip ? step.To! : step.From!;
            if (OnStrip(other))
            {
                Assert.Equal(other, guideOther);
            }
            else if (Regex.Match(other, @"^([TB][+-])(\d+)$") is { Success: true } rail)
            {
                Assert.True(Hole.TryParse(guideOther, out var hole), $"{id}: {guideOther} no es un hueco.");
                Assert.Equal(rails[rail.Groups[1].Value], hole.Row);
                Assert.Equal(int.Parse(rail.Groups[2].Value, CultureInfo.InvariantCulture), board.ColumnBeside(hole));
            }

            Assert.True(colorName[w.Groups[2].Value] == step.Color, $"{id} ({strip}): {step.Color} en la guía, {colorName[w.Groups[2].Value]} en el manual.");
            compared++;
        }

        Assert.Equal(20, compared);
    }

    [Fact]
    public void The_station_guide_replays_to_the_end_with_its_measurements_and_the_nets_of_the_layout()
    {
        var catalog = StudentTestSupport.ExportedCatalog();
        var guide = GuideJson.ReadFile(GuidePath);
        var session = new EditorSession(catalog);
        using var live = session.Live;
        int stages = 0;
        int reached = GuideReplay.Run(session, guide, step =>
        {
            Assert.True(session.GuideProgress!.Done[step], $"Paso {step + 1} «{guide.Steps[step].Text}»: {string.Join("; ", session.GuideProgress.Missing.Take(2).Concat(session.GuideProgress.Extra))} {session.Notice} {(session.GuideReadings.TryGetValue(step, out double read) ? read : null)}");
            if (guide.Steps[step].Kind != GuideStepKind.Check) return;
            stages++;
            StudentTestSupport.AssertConsistent(session.Views);
        });

        var progress = session.GuideProgress!;
        Assert.Equal(guide.Steps.Count - 1, reached);
        Assert.True(progress.Complete, string.Join("; ", progress.Missing));
        Assert.Empty(progress.Missing);
        Assert.Empty(progress.Extra);
        Assert.Equal(9, stages);
        Assert.DoesNotContain(session.Warnings, w => w.Severity == Severity.Error);

        // «Colocar» deja la referencia y el valor de la guía: RT1 es la de 5,6 kΩ.
        foreach (var place in guide.Steps.Where(s => s.Kind == GuideStepKind.Place))
        {
            var c = session.Views.Circuit.Component(place.Reference!);
            Assert.Equal(place.DefinitionId, c.DefinitionId);
            if (place.Value is { } value) Assert.Equal(value, c.Value);
            Assert.Equal(place.Table is null, session.Views.Layout.PlacementOf(place.Reference!)!.Anchor is not null);
        }

        // Cada medida, anotada sola y dentro de su tolerancia.
        output.WriteLine("| Paso | Medida | Esperado | Simulado |");
        for (int i = 0; i < guide.Steps.Count; i++)
        {
            if (guide.Steps[i] is not { Kind: GuideStepKind.Measure } m) continue;
            Assert.True(session.GuideReadings.TryGetValue(i, out double v), $"Paso {i + 1} sin lectura.");
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {i + 1} | {m.From} – {m.To} ({m.Function}) | {m.Expected} ± {m.Tolerance} | {v:0.0000} |"));
            Assert.True(GuideRunner.InRange(m, v), $"Paso {i + 1} «{m.Text}»: {v} frente a {m.Expected} ± {m.Tolerance}.");
        }

        // Las redes de la tabla de conexiones, en el Circuit y en el 3D, y ninguna unida a otra.
        var logical = CircuitAnalysis.Nodes(session.Views.Circuit, catalog);
        var physical = AutoPlace3D.Nets(session.Views.Circuit, session.Views.Layout, catalog);
        var nodeOf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (net, pins) in LayoutNets)
        {
            var nodes = pins.Select(p => logical.Node(GuideStep.ParsePin(p))).Distinct().ToList();
            Assert.True(nodes.Count == 1, $"{net}: {string.Join(", ", pins.Where(p => logical.Node(GuideStep.ParsePin(p)) != nodes[0]))} no está con {pins[0]}.");
            // En el 3D, por cables y tiras o por lo que la pieza une por dentro (los GND del NodeMCU, como en layout.js).
            var joined = new HashSet<string>(StringComparer.Ordinal) { pins[0] };
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var p in pins.Where(p => !joined.Contains(p)).ToList())
                {
                    var pin = GuideStep.ParsePin(p);
                    var bonds = catalog.Get(session.Views.Circuit.Component(pin.Component).DefinitionId).Bonds ?? [];
                    if (joined.Any(q => physical.Connected(GuideStep.ParsePin(q), pin) || GuideStep.ParsePin(q) is var o && o.Component == pin.Component && bonds.Any(b => b.Contains(o.Pin) && b.Contains(pin.Pin))))
                        grew = joined.Add(p);
                }
            }
            Assert.True(joined.Count == pins.Length, $"{net}: {string.Join(", ", pins.Except(joined))} no está unido en el 3D.");
            nodeOf[net] = nodes[0];
        }
        Assert.Equal(LayoutNets.Count, nodeOf.Values.Distinct().Count());
        Assert.Equal(22, LayoutNets.Count);
        // Nada más cableado: todo pin con cable es de alguna de esas redes.
        var listed = LayoutNets.Values.SelectMany(p => p).Select(GuideStep.ParsePin).ToHashSet();
        Assert.All(session.Views.Circuit.Wires.SelectMany(w => new[] { w.A, w.B }), p => Assert.Contains(p, listed));
    }

    [Fact]
    public void The_long_wires_of_the_loose_pieces_run_as_harnesses_with_one_lane_each()
    {
        var session = new EditorSession(StudentTestSupport.ExportedCatalog());
        using var live = session.Live;
        GuideReplay.Run(session, GuideJson.ReadFile(GuidePath));
        var views = session.Views;
        var loose = views.Layout.Placements.Where(p => p.Anchor is null).Select(p => p.Reference).ToHashSet();
        var runs = new List<(string Piece, float Lane, float From, float To, bool AlongX)>();
        var boxes = views.Layout.Placements.Select(p => (p.Reference, Box: AutoPlace3D.BoxOf(views.Catalog.Get(views.Circuit.Component(p.Reference).DefinitionId), p)))
            .Where(b => b.Box is not null).Select(b => (b.Reference, Box: b.Box!.Value)).ToList();
        var board = views.Layout.NewBoard()!;
        foreach (var wire in views.Layout.Wires)
        {
            var route = AutoPlace3D.Route(wire, views.Circuit, views.Layout, views.Catalog)!;
            // Entre el micro y un módulo suelto el mazo sale del micro.
            string? piece = new[] { wire.A.Pin?.Component, wire.B.Pin?.Component }.Where(c => c is not null && loose.Contains(c)).OrderBy(c => c == "M1" ? 0 : 1).FirstOrDefault();
            float dx = route.End.X - route.Start.X, dz = route.End.Z - route.Start.Z;
            if (piece is null || dx * dx + dz * dz < WireRoute.HarnessMin * WireRoute.HarnessMin) continue;
            // En planta, solo tramos a lo largo de X o de Z: nada de diagonales sobre la placa.
            for (int i = 1; i < route.Points.Count; i++)
            {
                var d = route.Points[i] - route.Points[i - 1];
                Assert.True(MathF.Abs(d.X) < 1e-6f || MathF.Abs(d.Z) < 1e-6f, $"{wire.Id} ({piece}) cruza en diagonal: {route.Points[i - 1]} → {route.Points[i]}");
            }
            Assert.True(route.Points.Max(p => p.Y) < 0.06f, $"{wire.A}–{wire.B} sube a {route.Points.Max(p => p.Y)}: {string.Join(" ", route.Points)}");
            // La entrada a un hueco cruza la placa en perpendicular a su lado largo (no a lo largo de una fila, sobre otros huecos) y desde el canto más cercano.
            Hole? HoleOf(Terminal t) => t.Hole ?? (t.Pin is { } p && !loose.Contains(p.Component) ? views.Layout.PlacementOf(p.Component)!.Anchor : null);
            var (holeA, holeB) = (HoleOf(wire.A), HoleOf(wire.B));
            var hole = holeB ?? holeA;
            int entry = hole is null ? -1 : holeB is not null ? route.Points.Count - 2 : 2;
            if (hole is { } h)
            {
                var plate = board.Boards[h.Board].Bounds;
                var (e0, e1) = (route.Points[entry - 1], route.Points[entry]);
                Assert.True(MathF.Abs(e1.X - e0.X) < 1e-6f, $"{wire.A}–{wire.B} entra a lo largo de la fila: {e0} → {e1}");
                var inHole = holeB is not null ? e1 : e0;
                var outside = holeB is not null ? e0 : e1;
                float inside = outside.Z < plate.Min.Z ? inHole.Z - plate.Min.Z : plate.Max.Z - inHole.Z;
                // Desde una pieza de fuera de la placa (el NTC, un módulo de arriba) entra por el canto que la mira; desde una de al lado (el micro), por el más cercano al hueco.
                var source = boxes.Single(b => b.Reference == piece).Box;
                bool facing = outside.Z < plate.Min.Z ? source.Max.Z < plate.Min.Z : source.Min.Z > plate.Max.Z;
                Assert.True(facing || inside <= (plate.Max.Z - plate.Min.Z) / 2 + 0.001f, $"{wire.A}–{wire.B} entra por el canto lejano ({inside * 1000:0.0} mm de placa)");
            }
            // Ni el carril ni la subida del pin pasan sobre otra pieza (el LM358, el micro, un módulo); la entrada sí puede, por encima de su propia tira.
            var own = new[] { wire.A.Pin?.Component, wire.B.Pin?.Component };
            for (int i = 2; i < route.Points.Count - 1; i++)
                for (int k = 1; k < 20 && i != entry; k++)
                {
                    var at = System.Numerics.Vector3.Lerp(route.Points[i - 1].ToNumerics(), route.Points[i].ToNumerics(), k / 20f);
                    foreach (var (reference, box) in boxes)
                        Assert.False(!own.Contains(reference) && at.X > box.Min.X + 0.001f && at.X < box.Max.X - 0.001f && at.Z > box.Min.Z + 0.001f && at.Z < box.Max.Z - 0.001f,
                            $"{wire.A}–{wire.B} ({piece}) pasa sobre {reference} en {at}");
                }
            // El tramo que corre por el carril: el de en medio (pin, subida, carril, entrada, bajada); si alguno se funde, el más largo.
            var (p0, p1) = route.Points.Count == 6 ? (route.Points[2], route.Points[3])
                : Enumerable.Range(1, route.Points.Count - 1).Select(i => (route.Points[i - 1], route.Points[i])).MaxBy(s => (s.Item2 - s.Item1).Length);
            bool alongX = MathF.Abs(p1.X - p0.X) > MathF.Abs(p1.Z - p0.Z);
            runs.Add((piece, alongX ? p0.Z : p0.X, MathF.Min(alongX ? p0.X : p0.Z, alongX ? p1.X : p1.Z), MathF.Max(alongX ? p0.X : p0.Z, alongX ? p1.X : p1.Z), alongX));
        }

        Assert.True(runs.Count(r => r.Piece == "M1") >= 8, $"{runs.Count(r => r.Piece == "M1")} cables del micro en mazo");
        // Dos cables de la misma pieza que corren en paralelo y se solapan van en carriles distintos.
        foreach (var r in runs)
            foreach (var o in runs)
                if (!r.Equals(o) && r.Piece == o.Piece && r.AlongX == o.AlongX && r.From < o.To - 0.005f && o.From < r.To - 0.005f)
                    Assert.True(MathF.Abs(r.Lane - o.Lane) >= WireRoute.LaneSpacing * 0.99f, $"{r.Piece}: dos cables en el carril {r.Lane}");
    }
}

/// <summary>Solo donde está el manual web de la estación (fuera del repositorio, como los modelos de ngspice).</summary>
internal sealed class StationLayoutFactAttribute : FactAttribute
{
    public const string LayoutPath = @"D:\cosas uni\Sensores\estacion_meteorologica\manual_armado\layout.js";

    public StationLayoutFactAttribute()
    {
        if (!File.Exists(LayoutPath)) Skip = $"no está {LayoutPath}";
    }
}
