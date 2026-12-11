// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Text.Json;
using System.Text.RegularExpressions;
using Unicomp.Core.Fabrication;
using Unicomp.Core.Mechanics;
using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

/// <summary>
/// El montaje de ejemplo del organizador de monedas (ronda M2.7) contra su proyecto: la lista de materiales de materiales.py y de
/// exportar.py (Datos\monedas\referencia.json, que sacó referencia.py), el inventario de docs\inventario-monedas.md, las cinco filas de
/// informes/esfuerzos.md, la exportación a impresión y el cambio en cadena de la ronda M2.6.
/// </summary>
public class CoinsMechanicsTests
{
    private static readonly Lazy<Assembly> Shipped = new(() =>
    {
        using var s = File.OpenRead(ShippedPath);
        return UnicompFile.Load(s);
    });

    private static string ShippedPath => Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "guias", CoinsMechanics.File);

    private static MechanicsModel Model() => Shipped.Value.Mechanics;

    private static List<CheckResult> Run(MechanicsModel m) => new StrengthChecks(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Run();

    /// <summary>guias\monedas-mecanica.unicomp es lo que arma <see cref="CoinsMechanics"/> desde el proyecto; con UNICOMP_REGENERAR=1 se reescribe.</summary>
    [CoinsFact]
    public void The_shipped_coin_assembly_is_the_built_one()
    {
        var built = CoinsMechanics.Build(Coins.Root);
        if (Environment.GetEnvironmentVariable("UNICOMP_REGENERAR") == "1")
        {
            using var fs = File.Create(ShippedPath);
            UnicompFile.Save(fs, built, null);
        }

        using var read = File.OpenRead(ShippedPath);
        var shipped = UnicompFile.Load(read);
        Assert.Equal(AssemblyJson.Write(built), AssemblyJson.Write(shipped));
        Assert.Equal(built.Mechanics.Meshes.Count, shipped.Mechanics.Meshes.Count);
    }

    [Fact]
    public void Every_printed_part_is_there_watertight_and_most_sit_in_the_assembly()
    {
        var m = Model();
        var printed = m.Parts.Where(p => p.Kind == PartKind.Imported).ToList();
        Assert.Equal(207 + 27, printed.Count);
        Assert.All(printed, p => Assert.True(m.MeshOf(p)?.IsClosed == true, p.Name));
        // Lo que no tiene sitio en el ensamble (remaches por agarre, pasadores) se apila a partir de x = 1200.
        var trayed = printed.Where(p => p.Pose.Position.X >= 1199).Select(p => p.Name).ToList();
        Assert.True(trayed.All(n => n.StartsWith("rem", StringComparison.Ordinal) || n.StartsWith("pasador", StringComparison.Ordinal)), "sin sitio: " + string.Join(", ", trayed.Where(n => !n.StartsWith("rem", StringComparison.Ordinal) && !n.StartsWith("pasador", StringComparison.Ordinal))));
        Assert.DoesNotContain(Run(m), c => c.Blocks);
        // Lo que encontró al ponerlas en su sitio: los soportes de motor del carro salen espejados de chasis.scad.
        Assert.Contains("mirror([0, 0, 1])", m.Parts.Single(p => p.Name == "soporte_motor_izq").Notes, StringComparison.Ordinal);
    }

    /// <summary>La lista de materiales: gramos y minutos de cada impresa como exportar.py (redondeados a 0,1 g y al minuto), y el total de la maqueta.</summary>
    [Fact]
    public void Printed_parts_weigh_and_take_what_materiales_py_and_exportar_py_say()
    {
        var m = Model();
        var lib = MechanicsLibraryTests.Materials();
        var reference = CoinsMechanics.Reference();
        foreach (var (key, minuteTolerance) in new[] { ("carro", 0.51), ("maqueta", 0.051) })
            foreach (var r in reference.GetProperty(key).EnumerateArray())
            {
                string name = r.GetProperty("pieza").GetString()!;
                var part = m.Parts.Single(p => p.Kind == PartKind.Imported && p.Name == name);
                var e = MechanicsBom.Printed(m, part, lib)!.Value;
                Assert.Equal(r.GetProperty("cantidad").GetInt32(), part.Quantity);
                double g = r.GetProperty("gramos").GetDouble(), min = r.GetProperty("minutos").GetDouble();
                Assert.True(Math.Abs(e.Grams - g) <= 0.051, $"{name}: {e.Grams:0.###} g en vez de {g}");
                Assert.True(Math.Abs(e.Minutes - min) <= minuteTolerance, $"{name}: {e.Minutes:0.##} min en vez de {min}");
            }

        double maqueta = m.Parts.Where(p => p.Kind == PartKind.Imported && !p.Group.StartsWith("Carro", StringComparison.Ordinal))
            .Sum(p => MechanicsBom.Printed(m, p, lib)!.Value.Grams * p.Quantity);
        // exportar.py suma los gramos ya redondeados de cada pieza (a 0,1 g, y a 0,01 los remaches, de los que van cientos): ±0,1 %.
        Assert.Equal(reference.GetProperty("maqueta_total_gramos").GetDouble(), maqueta, 3.0);
        var lines = MechanicsBom.Build(m, lib, MechanicsLibraryTests.Commercials());
        Assert.Equal(234, lines.Count(l => l.Group == "Piezas impresas"));
    }

    /// <summary>La ferretería del carro, renglón por renglón, la de materiales.py (la tabla «Lo que hay que comprar» del README).</summary>
    [Fact]
    public void Car_hardware_is_the_one_of_materiales_py()
    {
        var lines = MechanicsBom.Build(Model(), MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        var car = Model().Parts.Where(p => p.Group == "Carro: ferretería").ToList();
        var expected = new Dictionary<string, string[]>
        {
            ["Tornillo M3 × 20 + tuerca M3"] = ["DIN912-M3x20", "Tuerca M3 (rodillos guía)"],
            ["Tornillo M3 × 10 + tuerca M3"] = ["DIN912-M3x10", "Tuerca M3 (rueda loca)"],
            ["Arandela M3"] = ["DIN125-M3"],
            ["Rodamiento 623ZZ (3 × 10 × 4)"] = ["623-2Z"],
            ["Rueda loca de bola con brida de 2 agujeros"] = ["rueda-loca-3/4"],
            ["Bridas de 2,5 mm"] = ["Bridas de 2,5 mm"],
            ["Cinta PTFE de 10 a 12 mm"] = ["Cinta PTFE de 10 a 12 mm"],
            ["Espuma de 10 mm"] = ["Espuma de 10 mm"],
            ["Correa de velcro de 20 mm"] = ["Correa de velcro de 20 mm"],
            ["Elástico pequeño"] = ["Elástico pequeño"],
            ["Pegante instantáneo"] = ["Pegante instantáneo"],
            ["Pasacables de goma de 8 mm (opcional)"] = ["Pasacables de goma de 8 mm"],
        };
        var reference = CoinsMechanics.Reference().GetProperty("ferreteria").EnumerateArray().ToList();
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), reference.Select(r => r.GetProperty("item").GetString()!).Order(StringComparer.Ordinal));
        foreach (var r in reference)
        {
            string item = r.GetProperty("item").GetString()!;
            string cantidad = r.GetProperty("cantidad").GetString()!, qty = Regex.Match(cantidad, @"\d+").Value;
            foreach (string key in expected[item])
            {
                var part = car.Single(p => p.DefinitionId == key && (key != "DIN912-M3x10" || p.Name == "Tornillo M3 × 10") || p.Name == key);
                // «~40 cm»: una compra, con la medida en la nota.
                if (cantidad.Contains("cm", StringComparison.Ordinal)) Assert.Contains(qty + " cm", part.Notes, StringComparison.Ordinal);
                else Assert.True(part.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture) == qty, $"{item}: {part.Quantity} en vez de {qty}");
            }
        }

        Assert.Contains(lines, l => l.Name == "Rodamiento rígido de bolas 623-2Z" && l.Quantity == 4);
    }

    /// <summary>Se cruza con docs\inventario-monedas.md §2: cada comercial con su cantidad y cada kit impreso con su grupo.</summary>
    [Fact]
    public void The_assembly_crosses_with_the_coin_inventory()
    {
        string doc = File.ReadAllText(Path.Combine(Path.GetDirectoryName(MechanicsLibraryTests.BuildFile("x"))!, "..", "docs", "inventario-monedas.md"));
        var parts = Model().Parts;
        (string Row, Func<MechPart, bool> Match, int Qty)[] commercial =
        [
            ("Rodamientos 608ZZ", p => p.DefinitionId == "608-2Z", 8),
            ("Rodamiento con brida KFL08", p => p.DefinitionId == "KFL08", 1),
            ("Rodamientos 623ZZ", p => p.DefinitionId == "623-2Z", 4),
            ("Rueda loca de bola", p => p.DefinitionId == "rueda-loca-3/4", 1),
            ("Acoples flexibles", p => p.DefinitionId == "acople-flexible-5x8", 2),
            ("Acople rígido", p => p.DefinitionId == "acople-rigido-5x8", 1),
            ("Barras de acero calibrado", p => p.DefinitionId == "varilla-8", 2),
            ("Resorte de compresión", p => p.DefinitionId == "resorte-15x38", 1),
            ("Imán de neodimio", p => p.DefinitionId == "S-06-03-N", 1),
        ];
        foreach (var (row, match, qty) in commercial)
        {
            var line = doc.Split('\n').Single(l => l.StartsWith("| " + row, StringComparison.Ordinal));
            Assert.Contains($"| {qty} |", line, StringComparison.Ordinal);
            Assert.Equal(qty, parts.Where(match).Sum(p => p.Quantity));
        }

        // Tornillería (~40 en el inventario): las tallas que nombra están, de la norma que corresponde.
        foreach (var id in new[] { "DIN912-M3x10", "DIN912-M3x12", "DIN912-M4x16", "DIN912-M4x20", "DIN934-M3", "DIN934-M4", "DIN916-M3x10" })
            Assert.Contains(parts, p => p.DefinitionId == id);
        // Los kits impresos de §2 son grupos del montaje.
        foreach (var g in new[] { "Carro: chasis", "Carro: cuna", "Estructura: tubos", "Estructura: nodos", "Remaches", "Cinta de monedas", "Almacén de monedas", "Cinta de vasos", "Tapas, prensa y empujador", "Canaleta y muelle" })
            Assert.Contains(parts, p => p.Group == g);
    }

    private static void Near(double expected, double actual) => Assert.True(Math.Abs(actual - expected) <= 0.02 * Math.Abs(expected), $"{actual} en vez de {expected} (±2 %)");

    /// <summary>Las cinco filas de informes/esfuerzos.md, ahora en el ensamble (las piezas en su sitio y las cargas en coordenadas de Unicomp).</summary>
    [Fact]
    public void The_five_rows_of_esfuerzos_md_hold_in_the_assembly()
    {
        var r = Run(Model()).ToDictionary(c => c.Id);
        Near(1.43, r["E1"].Stress);
        Assert.Contains("flecha 0,29 mm", r["E1"].Why, StringComparison.Ordinal);
        Near(811, r["E2"].Allowable * r["E2"].Target);
        Near(4.04, r["E4"].Stress);
        // E5 con la sección impresa del ejemplo: más que los 2,07 MPa de esfuerzos.py con la llena (la prueba unitaria compara esa).
        Assert.InRange(r["E5"].Stress, 2.07 * 1.05, 2.07 * 2);
        Assert.False(r["E5"].Blocks);
        Near(0.57, r["E6"].Stress);
        Assert.Contains("a tracción", r["E3"].Why, StringComparison.Ordinal);
        Assert.Equal(36, r["CH1"].Stress, 0.6);
        Assert.Equal(38.8, r["CH4"].Stress, 0.1);
        Assert.All(r.Values.Where(c => c.Id.StartsWith("asiento", StringComparison.Ordinal)), c => Assert.False(c.Blocks));
    }

    /// <summary>Fabricar deja un STL por pieza impresa y un 3MF por tanda; las cinco del carro, como las de exportar.py (sin la de prueba).</summary>
    [Fact]
    public void Export_writes_one_stl_per_printed_part_and_the_batches()
    {
        var m = Model();
        var batches = PrintBatches.Build(m);
        Assert.Equal(["carro-chasis-1", "carro-cuna-1", "carro-electronica-1", "carro-motores-y-uniones-1", "carro-remaches-y-pasadores-1"],
            batches.Where(b => b.Name.StartsWith("carro", StringComparison.Ordinal)).Select(b => b.Name));
        int copies = m.Parts.Where(p => p.Kind == PartKind.Imported).Sum(p => p.Quantity);
        Assert.Equal(copies, batches.Sum(b => b.Items.Count));
        // La maqueta: las camas de exportar.py, con su brim y su separación; por grupo, cuántas y con cuántas piezas cada una.
        var expected = CoinsMechanics.Reference().GetProperty("maqueta_camas").EnumerateArray()
            .Select(c => (Group: c.GetProperty("grupo").GetString()!, Count: c.GetProperty("piezas").GetInt32())).ToList();
        var group = m.Parts.Where(p => p.Kind == PartKind.Imported).ToDictionary(p => p.Id, p => p.Group);
        var actual = batches.Where(b => !b.Name.StartsWith("carro", StringComparison.Ordinal)).Select(b => (Group: group[b.Items[0].PartId], b.Items.Count)).ToList();
        Assert.Equal(CoinsMechanics.Reference().GetProperty("maqueta_tandas").GetInt32(), actual.Count);
        Assert.Equal(expected.OrderBy(x => x.Group, StringComparer.Ordinal).ThenBy(x => x.Count), actual.OrderBy(x => x.Group, StringComparer.Ordinal).ThenBy(x => x.Count));
        string dir = Path.Combine(Path.GetTempPath(), "unicomp-monedas-" + Guid.NewGuid().ToString("N"));
        try
        {
            // D-015: sin interferencias no se escribe. Las de la maqueta dan tres choques con volumen (la tanda de impresión y la fila de
            // comprados se pisan con la cuna; pendiente de rehacer la maqueta, ver diseno-cad.md §4.6): bloquean, y lo demás va en ámbar.
            var real = new FabricationExport(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()) { Interference = Interference.Check(m, MechanicsLibraryTests.Commercials()) };
            Assert.Equal(["Choque pared_cuna_der – lengueta", "Choque pared_cuna_izq – zapata_guia", "Choque t_C1-C3 – Tornillo M4 × 20"],
                real.Blockers().Select(r => r[..r.IndexOf(':', StringComparison.Ordinal)]).Order(StringComparer.Ordinal));
            // Los escritores, con un informe sin choques (lo que dejaría la maqueta rehecha).
            var files = new FabricationExport(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()) { Title = "Monedas", Interference = new InterferenceReport() }.Write(dir);
            Assert.Equal(234, files.Count(f => f.Kind == "STL binario"));
            Assert.Equal(batches.Count, files.Count(f => f.Kind == "3MF por tanda"));
            using var s = File.OpenRead(files.First(f => f.Path.EndsWith("carro-chasis-1.3mf", StringComparison.Ordinal)).Path);
            var objects = ThreeMf.Read(s);
            Assert.All(objects, o => Assert.True(o.Mesh.IsClosed && o.Mesh.Min.X >= 9.9 && o.Mesh.Max.X <= 250.1 && Math.Abs(o.Mesh.Min.Z) < 1e-3, o.Name));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    /// <summary>M2.6: PLA → PETG en todas las impresas recalcula y lo cuenta; con el E del PETG la viga del pórtico flecta de más.</summary>
    [Fact]
    public void Pla_to_petg_on_every_printed_part_recalculates_and_counts()
    {
        var m = MechanicsAlternatives.Clone(Model());
        var report = MechanicsAlternatives.Chain(m, new PartChange(CoinsMechanics.Id("t_P1-P2_2"), "petg-fdm"), ChangeScope.SameMaterial,
            MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        Assert.Equal(234, report.Parts);
        Assert.DoesNotContain(m.Parts, p => p.MaterialId == "pla-fdm");
        Assert.True(report.ChecksRecalculated >= 10, report.Text);
        Assert.Contains("Viga del pórtico P1-P2 (continua sobre P1, el puntal y P2)", report.Worse);
        Assert.Contains(report.Blocking, b => b.Contains("flecha", StringComparison.Ordinal));
        Assert.Contains(report.Better, b => b.StartsWith("Calor", StringComparison.Ordinal));
        Assert.True(report.MassAfter > report.MassBefore, report.Text);
        Assert.Contains("234 piezas cambiadas", report.Text, StringComparison.Ordinal);
    }

    /// <summary>M2.6: 623 → 625 en los rodillos guía bloquea el asiento (el 625 tiene Ø 5 por dentro y el eje es el M3).</summary>
    [Fact]
    public void Bearing_623_to_625_blocks_the_seat()
    {
        var m = MechanicsAlternatives.Clone(Model());
        var bearing = m.Parts.Single(p => p.DefinitionId == "623-2Z");
        var alternatives = MechanicsAlternatives.For(m, bearing.Id, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        var a625 = alternatives.Single(a => a.Change.DefinitionId == "625-2Z");
        Assert.False(a625.Ok);
        Assert.Contains(a625.Fails, f => f.Contains("baila 2 mm", StringComparison.Ordinal));
        var report = MechanicsAlternatives.Chain(m, a625.Change, ChangeScope.SameReference, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        Assert.Equal(1, report.Parts);
        Assert.Equal(2, report.Blocking.Count(b => b.StartsWith("623 en el eje", StringComparison.Ordinal)));
        Assert.Throws<FabricationBlockedException>(() => new FabricationExport(m, MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials()).Write(Path.Combine(Path.GetTempPath(), "unicomp-no-debe-existir")));
    }

    /// <summary>M2.6: las alternativas de una impresa son los otros plásticos y más relleno, con su FS al vuelo y su masa.</summary>
    [Fact]
    public void Printed_part_alternatives_carry_their_safety_factor_and_mass()
    {
        var m = Model();
        var alternatives = MechanicsAlternatives.For(m, CoinsMechanics.Id("t_P1-P2_2"), MechanicsLibraryTests.Materials(), MechanicsLibraryTests.Commercials());
        Assert.Contains(alternatives, a => a.Change.MaterialId == "petg-fdm" && !a.Ok && a.Fails.Any(f => f.Contains("flecha", StringComparison.Ordinal)));
        Assert.Contains(alternatives, a => a.Change.Infill == 40 && a.Ok && a.MassGrams > 0);
        Assert.All(alternatives, a => Assert.True(a.WorstFs > 0));
    }
}
